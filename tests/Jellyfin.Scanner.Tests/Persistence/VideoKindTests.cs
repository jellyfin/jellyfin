using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Providers.MediaInfo;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Persistence;

/// <summary>
/// How a video is stored, such as in the image of a disc or in 3D, decides how it is probed and played. That goes for each version and
/// part on its own.
/// </summary>
[Collection(ServerHostTests.Name)]
public class VideoKindTests
{
    private const string Plain = "Up (2009)/Up (2009).mkv";

    private readonly ConcurrentDictionary<string, (VideoType? VideoType, IsoType? IsoType)> _probes = new();

    [Theory]
    [InlineData("Up (2009)/Up (2009) - 3d.hsbs.mkv", VideoType.VideoFile, null, Video3DFormat.HalfSideBySide)]
    [InlineData("Up (2009)/Up (2009) - bluray.iso", VideoType.Iso, IsoType.BluRay, null)]
    [InlineData("Up (2009)/Up (2009) - dvd.img", VideoType.Iso, IsoType.Dvd, null)]
    public async Task Version_IsStoredAsIfItWasAlone(string version, VideoType type, IsoType? isoType, Video3DFormat? format)
    {
        foreach (var files in new string[][] { [version], [version, Plain] })
        {
            _probes.Clear();
            await using var host = await CreateAsync(CollectionType.movies, files);

            Assert.Equal((type, isoType, format), GetKind(host, version));
            Assert.Equal((type, isoType), _probes[host.GetPath(version)]);

            // Neither a full scan nor a refresh forgets it. The refresh does not look at the files.
            await host.ScanAsync(ScanMode.ScanAll);
            Assert.Equal((type, isoType, format), GetKind(host, version));
            await host.GetService<IProviderManager>().RefreshFullItem(
                host.LibraryManager.GetItemById(GetVideo(host, version).PrimaryVersionId ?? GetVideo(host, version).Id)!,
                new MetadataRefreshOptions(new DirectoryService(host.FileSystem)) { MetadataRefreshMode = MetadataRefreshMode.FullRefresh },
                TestContext.Current.CancellationToken);
            Assert.Equal((type, isoType, format), GetKind(host, version));
            Assert.Equal((type, isoType), _probes[host.GetPath(version)]);
        }
    }

    [Theory]
    [InlineData("Up (2009) bluray/Up (2009)-cd1.iso", "Up (2009) bluray/Up (2009)-cd2.iso")]
    [InlineData("Up (2009)/Up (2009)-cd1.bluray.iso", "Up (2009)/Up (2009)-cd2.bluray.iso")]
    public async Task Parts_AreAllImages(params string[] files)
    {
        await using var host = await CreateAsync(CollectionType.movies, files);

        Assert.Equal(2, host.GetItems().OfType<Video>().Count());
        Assert.All(files, f => Assert.Equal((VideoType.Iso, IsoType.BluRay, null), GetKind(host, f)));
    }

    // A stub stands for a disc on a shelf. There is nothing in it that could be probed, but there is in the other version.
    [Theory]
    [InlineData("Up (2009)/Up (2009) - 1080p.mkv", "Up (2009)/Up (2009) - 720p.dvd.disc")]
    [InlineData("Up (2009)/Up (2009) - 1080p.mkv", "Up (2009)/Up (2009) - 2160p.dvd.disc")]
    public async Task Stub_CanBeAVersion(string video, string stub)
    {
        await using var host = await CreateAsync(CollectionType.movies, video, stub);

        Assert.Equal((VideoType.VideoFile, false), (GetVideo(host, video).VideoType, GetVideo(host, video).IsPlaceHolder));
        Assert.Equal((VideoType.Dvd, true), (GetVideo(host, stub).VideoType, GetVideo(host, stub).IsPlaceHolder));
        Assert.Equal([host.GetPath(video)], _probes.Keys);
        Assert.Single(await host.ScanAsync(), r => r.Plan.IsEmpty);
    }

    [Fact]
    public async Task EpisodeVersion_KeepsItsFormat()
    {
        const string Flat = "Show/Season 1/Show S01E01.mkv";
        const string Deep = "Show/Season 1/Show S01E01 - 3d.ftab.mkv";
        await using var host = await CreateAsync(CollectionType.tvshows, Flat, Deep);

        Assert.Equal((VideoType.VideoFile, null, Video3DFormat.FullTopAndBottom), GetKind(host, Deep));
        Assert.Equal((VideoType.VideoFile, null, null), GetKind(host, Flat));
    }

    private static Video GetVideo(PersistenceHost host, string file) => host.GetItems().OfType<Video>().Single(v => v.Path == host.GetPath(file));

    private static (VideoType VideoType, IsoType? IsoType, Video3DFormat? Format) GetKind(PersistenceHost host, string file)
    {
        var video = GetVideo(host, file);
        return (video.VideoType, video.IsoType, video.Video3DFormat);
    }

    private async Task<PersistenceHost> CreateAsync(CollectionType type, params string[] files)
    {
        var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Library", type, string.Join('\n', files)), s =>
        {
            var encoder = new Mock<IMediaEncoder>();
            encoder.Setup(e => e.GetPrimaryPlaylistVobFiles(It.IsAny<string>(), It.IsAny<uint?>())).Returns([]);
            encoder.Setup(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync((MediaInfoRequest request, CancellationToken _) =>
            {
                _probes[request.MediaSource.Path] = (request.MediaSource.VideoType, request.MediaSource.IsoType);
                return new MediaInfo { Container = "mkv", RunTimeTicks = TimeSpan.TicksPerHour, MediaStreams = [new() { Type = MediaStreamType.Video, Width = 1920, Height = 1080 }] };
            });
            s.AddSingleton(encoder.Object);
            s.AddSingleton<IMetadataProvider, ProbeProvider>();
        });
        for (var i = 0; i < files.Length; i++)
        {
            host.AddFile(files[i], 1000 + i);
        }

        await host.ScanAsync();
        return host;
    }
}
