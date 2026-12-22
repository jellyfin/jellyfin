using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Providers.MediaInfo;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Persistence;

/// <summary>
/// The chapters come from the probe in Stage 3, their images from a job in Stage 5. A file is also probed again without having changed.
/// </summary>
[Collection(ServerHostTests.Name)]
public class ChapterTests
{
    private const string Film = "Alpha (2000)/Alpha (2000) - 1080p.mkv";
    private const string Version = "Alpha (2000)/Alpha (2000) - 720p.mkv";

    private readonly List<(string Name, int Minutes)> _chapters = [("Opening", 0), ("Middle", 30)];

    [Theory]
    [InlineData(Film)]
    [InlineData(Version)]
    public async Task AddedSubtitle_KeepsImages(string video)
    {
        await using var host = await CreateAsync();
        await AddImagesAsync(host);

        host.AddFile(Path.ChangeExtension(video, ".es.srt"));
        var plan = (await host.ScanAsync())[0].Plan;

        Assert.Contains(plan.Operations, o => o.Item!.Path == host.GetPath(video) && o.Source!.WasProbed);
        Assert.Equal(["Opening /images/0.jpg", "Middle /images/30.jpg"], await GetChaptersAsync(host, video));
    }

    [Fact]
    public async Task FullRefresh_KeepsImagesOfTheChaptersThatAreStillThere()
    {
        await using var host = await CreateAsync();
        await AddImagesAsync(host);

        _chapters[1] = ("Moved", 40);
        _chapters[0] = ("Renamed", 0);
        await RefreshAsync(host, MetadataRefreshMode.FullRefresh);

        Assert.Equal(["Renamed /images/0.jpg", "Moved"], await GetChaptersAsync(host, Film));
    }

    /// <summary>
    /// The images show another file. The job makes new ones.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task ModifiedFile_LosesImages()
    {
        await using var host = await CreateAsync();
        await AddImagesAsync(host);

        host.FileSystem.AddFile(host.GetPath(Film), 7777, InMemoryFileSystem.Timestamp.AddDays(1));
        var plan = (await host.ScanAsync())[0].Plan;

        Assert.Equal(["Opening", "Middle"], await GetChaptersAsync(host, Film));
        Assert.Contains(plan.FollowUpJobs, j => j.JobType == PostProcessingJobTypes.ChapterImages);
    }

    [Fact]
    public async Task ChaptersPastTheEnd_AreNotStored()
    {
        _chapters.AddRange([("At the end", 60), ("Past the end", 90)]);

        await using var host = await CreateAsync();

        Assert.Equal(["Opening", "Middle"], await GetChaptersAsync(host, Film));
        Assert.Equal(["Opening", "Middle"], await GetChaptersAsync(host, Version));
    }

    [Theory]
    [InlineData(MetadataRefreshMode.ValidationOnly)]
    [InlineData(MetadataRefreshMode.Default)]
    [InlineData(MetadataRefreshMode.FullRefresh)]
    public async Task Refresh_KeepsChapters(MetadataRefreshMode mode)
    {
        await using var host = await CreateAsync();
        host.AddFile(Path.ChangeExtension(Film, ".es.srt"));

        await RefreshAsync(host, mode);

        Assert.Equal(["Opening", "Middle"], await GetChaptersAsync(host, Film));
    }

    private static Task RefreshAsync(PersistenceHost host, MetadataRefreshMode mode)
        => host.ScanAsync(new ScanRequest
        {
            Mode = ScanMode.MetadataOnly,
            ItemIds = [host.GetItem<Movie>(Film).Id],
            RefreshOptions = new ScanRefreshOptions { MetadataRefreshMode = mode, ImageRefreshMode = mode }
        });

    // What the job does.
    private static async Task AddImagesAsync(PersistenceHost host)
    {
        await using var context = host.CreateDbContext();
        foreach (var chapter in await context.Chapters.ToListAsync(TestContext.Current.CancellationToken))
        {
            (chapter.ImagePath, chapter.ImageDateModified) = ($"/images/{TimeSpan.FromTicks(chapter.StartPositionTicks).TotalMinutes}.jpg", InMemoryFileSystem.Timestamp);
        }

        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<IReadOnlyList<string>> GetChaptersAsync(PersistenceHost host, string path)
    {
        var id = host.GetItem<Movie>(path).Id;
        await using var context = host.CreateDbContext();
        var chapters = await context.Chapters.Where(c => c.ItemId.Equals(id)).OrderBy(c => c.ChapterIndex).ToListAsync(TestContext.Current.CancellationToken);
        Assert.All(chapters.Where(c => c.ImagePath is not null), c => Assert.Equal(InMemoryFileSystem.Timestamp, c.ImageDateModified));
        return chapters.Select(c => $"{c.Name} {c.ImagePath}".Trim()).ToList();
    }

    private async Task<PersistenceHost> CreateAsync()
    {
        var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, Film), AddProbe);
        host.AddFile(Film, 2000);
        host.AddFile(Version, 1000);
        await host.ScanAsync();
        return host;
    }

    private void AddProbe(IServiceCollection services)
    {
        var encoder = new Mock<IMediaEncoder>();
        encoder.Setup(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync((MediaInfoRequest request, CancellationToken _) =>
            request.MediaSource.Path.EndsWith(".srt", StringComparison.Ordinal)
                ? new MediaInfo { MediaStreams = [new() { Type = MediaStreamType.Subtitle, Codec = "subrip" }] }
                : new MediaInfo
                {
                    Container = "mkv",
                    RunTimeTicks = TimeSpan.TicksPerHour,
                    MediaStreams = [new() { Type = MediaStreamType.Video, Width = 1920, Height = 1080 }],
                    Chapters = _chapters.Select(c => new ChapterInfo { Name = c.Name, StartPositionTicks = c.Minutes * TimeSpan.TicksPerMinute }).ToArray()
                });
        services.AddSingleton(encoder.Object);
        services.AddSingleton(Mock.Of<IMediaAttachmentRepository>());
        services.AddSingleton<IMetadataProvider, ProbeProvider>();
    }
}
