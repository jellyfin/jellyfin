using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Providers.MediaInfo;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Persistence;

/// <summary>
/// An audio file next to a video is a track of it, which the probe finds. The video itself does not change when one is added or
/// removed.
/// </summary>
[Collection(ServerHostTests.Name)]
public class ExternalAudioTests
{
    private const string Video = "Alpha (2000)/Alpha (2000).mkv";
    private const string Audio = "Alpha (2000)/Alpha (2000).es.mka";

    [Fact]
    public async Task RemovedAndRestoredExternalAudio_ChangesTheTracks()
    {
        await using var host = await CreateAsync(Video, Audio);
        Assert.Equal([host.GetPath(Audio)], GetExternalAudio(host));

        host.Remove(Audio);
        await host.ScanAsync();
        Assert.Empty(GetExternalAudio(host));

        host.AddFile(Audio, 2000);
        await host.ScanAsync();
        Assert.Equal([host.GetPath(Audio)], GetExternalAudio(host));
    }

    [Fact]
    public async Task AddedExternalAudio_BecomesATrack()
    {
        await using var host = await CreateAsync(Video);
        Assert.Empty(GetExternalAudio(host));

        host.AddFile(Audio, 2000);
        await host.ScanAsync();

        Assert.Equal([host.GetPath(Audio)], GetExternalAudio(host));
    }

    private static List<string> GetExternalAudio(PersistenceHost host)
        => host.GetService<IMediaStreamRepository>()
            .GetMediaStreams(new MediaStreamQuery { ItemId = host.GetItem<Movie>(Video).Id })
            .Where(s => s.IsExternal && s.Type == MediaStreamType.Audio)
            .Select(s => s.Path)
            .ToList();

    private static async Task<PersistenceHost> CreateAsync(params string[] files)
    {
        var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, Video), AddProbe);
        for (var i = 0; i < files.Length; i++)
        {
            host.AddFile(files[i], 1000 + (i * 1000));
        }

        await host.ScanAsync();
        return host;
    }

    private static void AddProbe(IServiceCollection services)
    {
        var encoder = new Mock<IMediaEncoder>();
        encoder.Setup(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync((MediaInfoRequest request, CancellationToken _) =>
            request.MediaSource.Path.EndsWith(".mka", StringComparison.Ordinal)
                ? new MediaInfo { MediaStreams = [new() { Type = MediaStreamType.Audio, Codec = "aac" }] }
                : new MediaInfo
                {
                    Container = "mkv",
                    RunTimeTicks = TimeSpan.TicksPerHour,
                    MediaStreams = [new() { Type = MediaStreamType.Video, Width = 1920, Height = 1080 }, new() { Type = MediaStreamType.Audio }]
                });
        services.AddSingleton(encoder.Object);
        services.AddSingleton(Mock.Of<IMediaAttachmentRepository>());
        services.AddSingleton<IMetadataProvider, ProbeProvider>();
    }
}
