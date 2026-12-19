using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Persistence;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.PostProcessing;

/// <summary>
/// What a scan leaves in the queue.
/// </summary>
[Collection(LegacyScannerTests.Name)]
public class ScanTests
{
    private const string A = "A (2000)/A (2000).mkv";
    private const string B = "B (2000)/B (2000).mkv";

    [Fact]
    public async Task NewAndChangedFiles_AreQueuedWithoutWaitingForTheJobs()
    {
        // Nothing runs the jobs here, so a scan that waits for them would not end.
        await using var host = await PersistenceHost.CreateAsync(CreateLibrary(A, B));
        await host.ScanAsync();

        var a = host.GetItem<Movie>(A).Id;
        var jobs = GetJobs(host);
        Assert.Equal(10, jobs.Count);
        Assert.Equal(
            [
                PostProcessingJobTypes.Subtitles,
                PostProcessingJobTypes.ChapterImages,
                PostProcessingJobTypes.MediaSegments,
                PostProcessingJobTypes.Keyframes,
                PostProcessingJobTypes.Trickplay
            ],
            jobs.Where(j => j.ItemId.Equals(a)).OrderByDescending(j => j.Priority).Select(j => j.JobType));
        Assert.All(jobs, j => Assert.True(j.Priority > 0 && j.CorrelationId is not null && !j.IgnoresSchedule));

        await host.ScanAsync();
        Assert.Equal(jobs.Select(j => j.CorrelationId), GetJobs(host).Select(j => j.CorrelationId));

        host.FileSystem.AddFile(host.GetPath(A), 4096, DateTime.UtcNow);
        host.Remove("B (2000)");
        await host.ScanAsync();
        jobs = GetJobs(host);
        Assert.Equal(5, jobs.Count);
        Assert.All(jobs, j => Assert.Equal(a, j.ItemId));
    }

    [Fact]
    public async Task WorkThatTheLibraryWantsWithTheScan_DoesNotWaitForItsTime()
    {
        await using var host = await PersistenceHost.CreateAsync(CreateLibrary(A));
        var options = host.LibraryManager.GetLibraryOptions(host.LibraryManager.GetItemById(host.LibraryId)!);
        options.ExtractChapterImagesDuringLibraryScan = true;
        await host.ScanAsync();
        Assert.Equal([PostProcessingJobTypes.ChapterImages], GetJobs(host).Where(j => j.IgnoresSchedule).Select(j => j.JobType));

        options.ExtractChapterImagesDuringLibraryScan = false;
        options.ExtractTrickplayImagesDuringLibraryScan = true;
        host.AddFile(B);
        await host.ScanAsync();
        var b = host.GetItem<Movie>(B).Id;
        Assert.Equal([PostProcessingJobTypes.Trickplay], GetJobs(host).Where(j => j.IgnoresSchedule && j.ItemId.Equals(b)).Select(j => j.JobType));
    }

    [Fact]
    public async Task Songs_HaveTheirOwnJobs()
    {
        const string Song = "Artist/Album/01 - Song.mp3";
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Music", CollectionType.music, Song));
        await host.ScanAsync();

        var jobs = GetJobs(host);
        Assert.All(jobs, j => Assert.Equal(host.GetItem<Audio>(Song).Id, j.ItemId));
        Assert.Equal(
            [PostProcessingJobTypes.Lyrics, PostProcessingJobTypes.MediaSegments, PostProcessingJobTypes.AudioNormalization],
            jobs.OrderByDescending(j => j.Priority).Select(j => j.JobType));
    }

    [Fact]
    public async Task BrokenQueue_DoesNotBreakTheScan()
    {
        var queue = new Mock<IPostProcessingQueue>();
        queue.Setup(q => q.EnqueueAsync(It.IsAny<IReadOnlyCollection<PostProcessingJob>>(), It.IsAny<CancellationToken>())).Throws(new InvalidOperationException("Broken"));
        await using var host = await PersistenceHost.CreateAsync(CreateLibrary(A), s => s.AddSingleton(queue.Object));

        var (input, request) = await host.CreateInputAsync();
        var result = await host.GetService<Jellyfin.Scanner.Persistence.PersistenceRunner>().RunAsync(input, request, TestContext.Current.CancellationToken);

        Assert.True(result.Committed);
        host.GetItem<Movie>(A);
        Assert.Single(host.Errors);
    }

    private static FixtureLibrary CreateLibrary(params string[] files) => new("Movies", CollectionType.movies, string.Join('\n', files));

    private static List<PostProcessingJobEntity> GetJobs(PersistenceHost host)
    {
        using var context = host.CreateDbContext();
        return context.PostProcessingJobs.AsNoTracking().OrderBy(j => j.Id).ToList();
    }
}
