using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Providers.MediaInfo;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;
using Song = MediaBrowser.Controller.Entities.Audio.Audio;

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

    private readonly ConcurrentQueue<string> _probes = new();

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

    // With the audio file there, the subtitle is named after that one as well. It is still a track of the video.
    [Theory]
    [InlineData(Video)]
    [InlineData(Video, Audio)]
    public async Task AddedSubtitle_BecomesATrack(params string[] files)
    {
        const string Subtitle = "Alpha (2000)/Alpha (2000).es.srt";
        await using var host = await CreateAsync(files);
        Assert.Empty(GetExternal(host, MediaStreamType.Subtitle));

        host.AddFile(Subtitle, 3000);
        await host.ScanAsync();

        Assert.Equal([host.GetPath(Subtitle)], GetExternal(host, MediaStreamType.Subtitle));

        _probes.Clear();
        await host.ScanAsync();
        Assert.Empty(_probes);
    }

    // The version is not an item of its own to the scan, so the look at its new subtitle has to go through the video it belongs to.
    [Fact]
    public async Task AddedAndRemovedSubtitleOfVersion_ChangesTheVersion()
    {
        const string Version = "Alpha (2000)/Alpha (2000) - 4K.mkv";
        const string Subtitle = "Alpha (2000)/Alpha (2000) - 4K.es.srt";
        await using var host = await CreateAsync(Video, Version);

        host.AddFile(Subtitle, 3000);
        await host.ScanAsync();
        Assert.Equal([host.GetPath(Subtitle)], GetExternal(host, MediaStreamType.Subtitle, Version));
        Assert.Empty(GetExternal(host, MediaStreamType.Subtitle));

        host.Remove(Subtitle);
        await host.ScanAsync();
        Assert.Empty(GetExternal(host, MediaStreamType.Subtitle, Version));
    }

    // Only the first of two lyrics files is stored as a stream.
    [Theory]
    [InlineData("Band/Album/Song.mp3", "Band/Album/Song.lrc")]
    [InlineData("Band/Album/Song.3gp", "Band/Album/Song.lrc")]
    [InlineData("Band/Album/Song.mp3", "Band/Album/Song.lrc", "Band/Album/Song.txt")]
    public async Task AddedLyrics_ChangeTheSongOnce(string song, params string[] lyrics)
    {
        await using var host = await CreateAsync(CollectionType.music, song);

        Array.ForEach(lyrics, l => host.AddFile(l, 3000));
        await host.ScanAsync();
        Assert.Equal([host.GetPath(lyrics[0])], GetExternal(host, MediaStreamType.Lyric, song));

        _probes.Clear();
        await host.ScanAsync();
        Assert.Empty(_probes);
        Assert.Empty(host.Events);
    }

    [Theory]
    [InlineData("Band/Album/Song.lrc")]
    [InlineData("Band/Album/Song.lrc", "Band/Album/Song.txt")]
    public async Task RemovedLyrics_ChangeTheSong(string removed, params string[] remaining)
    {
        const string Path = "Band/Album/Song.mp3";
        await using var host = await CreateAsync(CollectionType.music, [Path, removed, .. remaining]);
        Assert.Equal([host.GetPath(removed)], GetExternal(host, MediaStreamType.Lyric, Path));

        host.Remove(removed);
        await host.ScanAsync();

        Assert.Equal(remaining.Select(host.GetPath), GetExternal(host, MediaStreamType.Lyric, Path));
        Assert.Equal(remaining.Length > 0, host.GetItem<Song>(Path).HasLyrics);
    }

    // The extensions of these files are used for videos and for songs. Only Stage 3 knows that what is next to them is no stream.
    [Theory]
    [InlineData(CollectionType.homevideos, "Trip/Clip.3gp", "Trip/Clip.txt")]
    [InlineData(CollectionType.homevideos, "Trip/Clip.nsv", "Trip/Clip.lrc")]
    [InlineData(CollectionType.music, "Band/Album/Song.3gp", "Band/Album/Song.en.srt")]
    public async Task FileThatIsNoStream_ChangesNothing(CollectionType type, string media, string other)
    {
        await using var host = await CreateAsync(type, media, other);
        Assert.Contains(host.GetItems(), i => i.Path == host.GetPath(media));

        _probes.Clear();
        await host.ScanAsync();

        Assert.Empty(_probes);
        Assert.Empty(host.Events);
    }

    // The last three have the extension of an audio file, but only point to one, so the probe never records them. In a library of
    // home videos a .strm is not a version of the video next to it, which the probe would read from the disk.
    [Theory]
    [InlineData(Audio, true)]
    [InlineData("Alpha (2000)/Alpha (2000).en.strm", false)]
    [InlineData("Alpha (2000)/Alpha (2000).cue", false)]
    [InlineData("Alpha (2000)/Alpha (2000).pls", false)]
    public async Task UnchangedFiles_AreNotProbedAgain(string file, bool isTrack)
    {
        await using var host = await CreateAsync(CollectionType.homevideos, Video, file);
        Assert.Equal(isTrack ? [host.GetPath(file)] : [], GetExternalAudio(host));

        _probes.Clear();
        await host.ScanAsync();

        Assert.Empty(_probes);
        Assert.Empty(host.Events);
    }

    private static List<string> GetExternalAudio(PersistenceHost host) => GetExternal(host, MediaStreamType.Audio);

    private static List<string> GetExternal(PersistenceHost host, MediaStreamType type, string item = Video)
        => host.GetService<IMediaStreamRepository>()
            .GetMediaStreams(new MediaStreamQuery { ItemId = host.GetItems().Single(i => i.Path == host.GetPath(item)).Id })
            .Where(s => (s.IsExternal || s.Type == MediaStreamType.Lyric) && s.Type == type)
            .Select(s => s.Path)
            .ToList();

    private Task<PersistenceHost> CreateAsync(params string[] files) => CreateAsync(CollectionType.movies, files);

    private async Task<PersistenceHost> CreateAsync(CollectionType type, params string[] files)
    {
        var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Library", type, files[0]), AddProbe);
        for (var i = 0; i < files.Length; i++)
        {
            host.AddFile(files[i], 1000 + (i * 1000));
        }

        await host.ScanAsync();
        return host;
    }

    private void AddProbe(IServiceCollection services)
    {
        var encoder = new Mock<IMediaEncoder>();
        encoder.Setup(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync((MediaInfoRequest request, CancellationToken _) =>
        {
            _probes.Enqueue(request.MediaSource.Path);
            return System.IO.Path.GetExtension(request.MediaSource.Path) switch
            {
                ".mka" => new MediaInfo { MediaStreams = [new() { Type = MediaStreamType.Audio, Codec = "aac" }] },
                ".mp3" or ".3gp" or ".nsv" => new MediaInfo { RunTimeTicks = TimeSpan.TicksPerMinute, MediaStreams = [new() { Type = MediaStreamType.Audio }] },
                ".mkv" => new MediaInfo
                {
                    Container = "mkv",
                    RunTimeTicks = TimeSpan.TicksPerHour,
                    MediaStreams = [new() { Type = MediaStreamType.Video, Width = 1920, Height = 1080 }, new() { Type = MediaStreamType.Audio }]
                },

                ".srt" => new MediaInfo { MediaStreams = [new() { Type = MediaStreamType.Subtitle, Codec = "subrip" }] },

                // What ffprobe makes of a .pls. It cannot read a .cue at all, which comes to the same thing.
                _ => new MediaInfo { MediaStreams = [new() { Type = MediaStreamType.Subtitle, Codec = "lrc" }] }
            };
        });
        services.AddSingleton(encoder.Object);
        services.AddSingleton<IFileScanInterceptor, ShortcutFilter>();
        services.AddSingleton<IMetadataProvider, ProbeProvider>();
    }

    // The probe reads a .strm from the disk, so it is left out as an item. It is still next to the video.
    private sealed class ShortcutFilter : IFileScanInterceptor
    {
        public string Name => "Shortcuts";

        public int Order => 0;

        public ValueTask<ScannedFile?> InterceptAsync(ScannedFile file, ScanContext context, CancellationToken cancellationToken)
            => ValueTask.FromResult(file.Path.EndsWith(".strm", StringComparison.Ordinal) ? null : file);
    }
}
