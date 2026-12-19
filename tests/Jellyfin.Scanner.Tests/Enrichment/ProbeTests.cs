using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Providers.MediaInfo;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Enrichment;

[Collection(LegacyScannerTests.Name)]
public sealed class ProbeTests : IDisposable
{
    private readonly EnrichmentHost _host = new([], [typeof(ProbeProvider)]);
    private readonly List<string> _probedPaths = [];

    public ProbeTests()
    {
        _host.MediaEncoder.Setup(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync((MediaInfoRequest request, CancellationToken _) =>
        {
            _probedPaths.Add(request.MediaSource.Path);
            return request.MediaSource.Path.EndsWith(".srt", StringComparison.Ordinal)
                ? new MediaInfo { MediaStreams = [new() { Type = MediaStreamType.Subtitle, Codec = "subrip" }] }
                : CreateMediaInfo();
        });
    }

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task Enrich_NewVideo_ReturnsWhatTheProbeFound()
    {
        _host.FileSystem.AddFile(EnrichmentHost.LibraryPath + "/Movie/Movie.de.srt");

        var result = await _host.EnrichAsync(EnrichmentHost.Identify(_host.CreateItem<Movie>("Movie/Movie.mkv")));

        Assert.True(result.WasProbed);
        Assert.Equal(
            [(0, MediaStreamType.Subtitle, true), (1, MediaStreamType.Video, false), (2, MediaStreamType.Audio, false)],
            result.MediaStreams.Select(s => (s.Index, s.Type, s.IsExternal)));
        Assert.Equal("Opening", Assert.Single(result.Chapters).Name);
        Assert.Equal("font.ttf", Assert.Single(result.Attachments).FileName);
        var movie = Assert.IsType<Movie>(result.Item);
        Assert.Equal((TimeSpan.TicksPerHour, 1920, 1080, "mkv"), (movie.RunTimeTicks, movie.Width, movie.Height, movie.Container));
        Assert.Equal([EnrichmentHost.LibraryPath + "/Movie/Movie.de.srt"], movie.SubtitleFiles);
        Assert.True(movie.HasSubtitles);
        Assert.Empty(_host.Writes);
        Assert.Empty(_host.Errors);
    }

    [Theory]
    [InlineData(FileChangeKind.Unchanged, false, 0)]
    [InlineData(FileChangeKind.Changed, false, 1)]
    [InlineData(FileChangeKind.Unchanged, true, 1)]
    public async Task Enrich_KnownVideo_ProbedOnlyIfChangedOrForced(FileChangeKind change, bool isForced, int probes)
    {
        AddStored();
        var options = isForced ? new ScanRefreshOptions { MetadataRefreshMode = MetadataRefreshMode.FullRefresh } : null;

        var result = await _host.EnrichAsync(EnrichmentHost.Identify(_host.CreateItem<Movie>("Movie/Movie.mkv"), change), _host.CreateOptions(options));

        Assert.Equal(probes, _probedPaths.Count);
        Assert.Equal(probes > 0, result.WasProbed);
        Assert.Equal(probes > 0, result.MetadataChanged);
    }

    /// <summary>
    /// The refresh interval makes an item due for new metadata, but its file is still the same.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Enrich_UnchangedVideoIsDueForRefresh_NotProbed()
    {
        _host.LibraryOptions.AutomaticRefreshIntervalDays = 30;
        AddStored(m => m.DateLastRefreshed = DateTime.UtcNow.AddDays(-31));

        await _host.EnrichAsync(EnrichmentHost.Identify(_host.CreateItem<Movie>("Movie/Movie.mkv"), FileChangeKind.Unchanged));

        Assert.Empty(_probedPaths);
    }

    [Fact]
    public async Task Enrich_FileNamesPeople_AreReturned()
    {
        var info = CreateMediaInfo();
        info.People = [new() { Name = "From the file", Type = PersonKind.Actor }];
        _host.MediaEncoder.Setup(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(info);

        var result = await _host.EnrichAsync(EnrichmentHost.Identify(_host.CreateItem<Movie>("Movie/Movie.mkv")));

        Assert.Equal("From the file", Assert.Single(result.People).Name);
        Assert.Empty(_host.Writes);
    }

    [Fact]
    public async Task Enrich_SubtitleAddedToUnchangedVideo_IsProbed()
    {
        AddStored();
        _host.FileSystem.AddFile(EnrichmentHost.LibraryPath + "/Movie/Movie.de.srt");

        var result = await _host.EnrichAsync(EnrichmentHost.Identify(_host.CreateItem<Movie>("Movie/Movie.mkv"), FileChangeKind.Unchanged));

        Assert.True(result.WasProbed);
        Assert.Contains(result.MediaStreams, s => s.IsExternal && s.Type == MediaStreamType.Subtitle);
    }

    [Fact]
    public async Task Enrich_ProbingNotAllowed_NotProbed()
    {
        var options = _host.CreateOptions() with { AllowMediaProbe = false };

        var result = await _host.EnrichAsync(EnrichmentHost.Identify(_host.CreateItem<Movie>("Movie/Movie.mkv")), options);

        Assert.Empty(_probedPaths);
        Assert.False(result.WasProbed);
    }

    [Fact]
    public async Task Enrich_ProbeFails_IsTriedAgainInNextScan()
    {
        _host.MediaEncoder.Setup(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("Not a video."));

        var result = await _host.EnrichAsync(EnrichmentHost.Identify(_host.CreateItem<Movie>("Movie/Movie.mkv")));

        Assert.False(result.WasProbed);
        Assert.Equal(default, result.Item.DateLastRefreshed);
    }

    /// <summary>
    /// The song is locked, because its tags would be read from the disk otherwise.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Enrich_NewSongWithLyrics_LyricsAreAStream()
    {
        _host.FileSystem.AddFile(EnrichmentHost.LibraryPath + "/Album/Song.lrc");

        var result = await _host.EnrichAsync(EnrichmentHost.Identify(_host.CreateItem<Audio>("Album/Song.mp3", s => s.IsLocked = true)));

        Assert.Equal(EnrichmentHost.LibraryPath + "/Album/Song.lrc", Assert.Single(result.MediaStreams, s => s.Type == MediaStreamType.Lyric).Path);
        var song = Assert.IsType<Audio>(result.Item);
        Assert.True(song.HasLyrics);
        Assert.Equal([EnrichmentHost.LibraryPath + "/Album/Song.lrc"], song.LyricFiles);
        Assert.Empty(_host.Writes);
    }

    /// <summary>
    /// Providers that take an image from the video need to know its streams, which are not in the database yet.
    /// </summary>
    /// <param name="provider">The type of the provider.</param>
    /// <param name="expected">The index of the stream that it takes the image from.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData(typeof(VideoImageProvider), 0)]
    [InlineData(typeof(EmbeddedImageProvider), 7)]
    public async Task Enrich_NewVideo_ImageComesFromProbedStreams(Type provider, int expected)
    {
        using var host = new EnrichmentHost(null, [typeof(ProbeProvider), provider]);
        var info = CreateMediaInfo();
        if (provider == typeof(EmbeddedImageProvider))
        {
            info.MediaAttachments = [new() { FileName = "font.ttf", Index = 6 }, new() { FileName = "cover.jpg", Index = 7 }];
        }

        var indexes = new List<int?>();
        host.MediaEncoder.Setup(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(info);
        host.MediaEncoder
            .Setup(e => e.ExtractVideoImage(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<MediaSourceInfo>(), It.IsAny<MediaStream>(), It.IsAny<Video3DFormat?>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .Callback((string _, string _, MediaSourceInfo _, MediaStream s, Video3DFormat? _, TimeSpan? _, CancellationToken _) => indexes.Add(s.Index))
            .ReturnsAsync("/cache/frame.jpg");
        host.MediaEncoder
            .Setup(e => e.ExtractVideoImage(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<MediaSourceInfo>(), It.IsAny<MediaStream>(), It.IsAny<int?>(), It.IsAny<ImageFormat?>(), It.IsAny<CancellationToken>()))
            .Callback((string _, string _, MediaSourceInfo _, MediaStream _, int? index, ImageFormat? _, CancellationToken _) => indexes.Add(index))
            .ReturnsAsync("/cache/cover.jpg");

        await host.EnrichAsync(EnrichmentHost.Identify(host.CreateItem<Movie>("Movie/Movie.mkv")));

        Assert.Equal([expected], indexes);
        host.MediaSourceManager.Verify(m => m.GetMediaStreams(It.IsAny<MediaStreamQuery>()), Times.Never);
        host.MediaSourceManager.Verify(m => m.GetMediaAttachments(It.IsAny<Guid>()), Times.Never);
    }

    [Theory]
    [InlineData(null, null, "0 1 2")]
    [InlineData(null, 1, "1")]
    [InlineData(MediaStreamType.Video, null, "0 2")]
    [InlineData(MediaStreamType.Video, 2, "2")]
    [InlineData(MediaStreamType.Video, 1, "")]
    public void Filter_ProbedStreams_LikeQuery(MediaStreamType? type, int? index, string expected)
    {
        MediaStream[] streams = [new() { Type = MediaStreamType.Video, Index = 0 }, new() { Type = MediaStreamType.Audio, Index = 1 }, new() { Type = MediaStreamType.Video, Index = 2 }];

        Assert.Equal(expected, string.Join(' ', new MediaStreamQuery { Type = type, Index = index }.Filter(streams).Select(s => s.Index)));
    }

    /// <summary>
    /// Without a probe, the stored streams are still right.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Enrich_UnchangedVideoWithoutImage_ImageComesFromStoredStreams()
    {
        using var host = new EnrichmentHost(null, [typeof(ProbeProvider), typeof(VideoImageProvider)]);
        var movie = host.CreateItem<Movie>("Movie/Movie.mkv", m => (m.DateModified, m.DefaultVideoStreamIndex) = (InMemoryFileSystem.Timestamp, 3));
        host.Library.Items.Add(movie);
        var options = host.CreateOptions(new ScanRefreshOptions { ImageRefreshMode = MetadataRefreshMode.FullRefresh }) with { AllowMediaProbe = false };

        await host.EnrichAsync(EnrichmentHost.Identify(movie, FileChangeKind.Unchanged), options);

        host.MediaSourceManager.Verify(m => m.GetMediaStreams(It.Is<MediaStreamQuery>(q => q.Index == 3)), Times.Once);
    }

    private static MediaInfo CreateMediaInfo() => new()
    {
        Container = "mkv",
        RunTimeTicks = TimeSpan.TicksPerHour,
        MediaStreams = [new() { Type = MediaStreamType.Video, Width = 1920, Height = 1080 }, new() { Type = MediaStreamType.Audio }],
        MediaAttachments = [new() { FileName = "font.ttf" }],
        Chapters = [new() { Name = "Opening" }]
    };

    private void AddStored(Action<Movie>? configure = null)
        => _host.Library.Items.Add(_host.CreateItem<Movie>("Movie/Movie.mkv", m =>
        {
            (m.DateLastRefreshed, m.DateModified, m.RunTimeTicks) = (DateTime.UtcNow, InMemoryFileSystem.Timestamp, TimeSpan.TicksPerHour);
            m.PresentationUniqueKey = m.CreatePresentationUniqueKey();
            configure?.Invoke(m);
        }));
}
