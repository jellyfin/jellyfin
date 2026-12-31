using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.PostProcessing.Handlers.Audio;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Lyrics;
using MediaBrowser.Model.Providers;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.PostProcessing;

/// <summary>
/// The handlers of the jobs for songs and albums.
/// </summary>
[Collection(ServerHostTests.Name)]
public class AudioHandlerTests
{
    private const string First = "Artist/Album/01 - First.mp3";
    private const string Second = "Artist/Album/02 - Second.mp3";
    private const string Single = "Artist/Single/01 - Single.mp3";

    [Fact]
    public async Task Lyrics_AreDownloadedIfThereAreNone()
    {
        await using var host = await CreateAsync();
        var song = host.Library.GetItem<Audio>(First);
        host.Lyrics.Setup(l => l.GetSupportedProviders(It.IsAny<BaseItem>())).Returns([new LyricProviderInfo { Name = "P", Id = "p" }]);
        host.Lyrics.Setup(l => l.SearchLyricsAsync(It.IsAny<LyricSearchRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);

        // Nothing found.
        Assert.Equal(PostProcessingJobOutcome.Completed, await HandleAsync(host, PostProcessingJobTypes.Lyrics, song));

        host.Options.DisabledLyricFetchers = ["Off"];
        host.Lyrics
            .Setup(l => l.SearchLyricsAsync(
                It.Is<LyricSearchRequest>(r => r.MediaPath == song.Path && r.IsAutomated && r.DisabledLyricFetchers.Single() == "Off"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new RemoteLyricInfoDto { Id = "first", ProviderName = "P", Lyrics = new LyricDto() }, new RemoteLyricInfoDto { Id = "second", ProviderName = "P", Lyrics = new LyricDto() }]);
        Assert.Equal(PostProcessingJobOutcome.Completed, await HandleAsync(host, PostProcessingJobTypes.Lyrics, song));
        host.Lyrics.Verify(l => l.DownloadLyricsAsync(It.Is<Audio>(a => a.Id.Equals(song.Id)), host.Options, "first", It.IsAny<CancellationToken>()), Times.Once);

        host.Lyrics.Invocations.Clear();
        host.Streams.Add(new MediaStream { Type = MediaStreamType.Lyric });
        Assert.Equal(PostProcessingJobOutcome.Skipped, await HandleAsync(host, PostProcessingJobTypes.Lyrics, song));
        host.Lyrics.Verify(l => l.SearchLyricsAsync(It.IsAny<LyricSearchRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Normalization_MeasuresASongOnce()
    {
        await using var host = await CreateAsync();
        var song = host.Library.GetItem<Audio>(First);

        Assert.Equal(PostProcessingJobOutcome.Skipped, await HandleAsync(host, PostProcessingJobTypes.AudioNormalization, song));
        host.Meter.VerifyNoOtherCalls();

        host.Options.EnableLUFSScan = true;
        Assert.Equal(PostProcessingJobOutcome.Retry, await HandleAsync(host, PostProcessingJobTypes.AudioNormalization, song));
        Assert.Null(host.Library.GetItem<Audio>(First).LUFS);

        SetLoudness(host, -9.5f, First);
        Assert.Equal(PostProcessingJobOutcome.Completed, await HandleAsync(host, PostProcessingJobTypes.AudioNormalization, song));
        Assert.Equal(-9.5f, host.Library.GetItem<Audio>(First).LUFS);
        Assert.Equal(-9.5f, host.Library.LibraryManager.GetItemById(song.Id)!.LUFS);

        // Nobody knows of a change to the file, so what is stored is right. The album has its own job then.
        Assert.Equal(PostProcessingJobOutcome.Skipped, await HandleAsync(host, PostProcessingJobTypes.AudioNormalization, song));
        Assert.Empty(host.Queue.Jobs);
    }

    [Fact]
    public async Task Normalization_ModifiedFile_IsMeasuredAgainAndSoIsTheAlbum()
    {
        await using var host = await CreateAsync();
        host.Options.EnableLUFSScan = true;
        var song = host.Library.GetItem<Audio>(First);
        song.LUFS = -20;
        host.Library.Save(song);
        SetLoudness(host, -9.5f, First);

        Assert.Equal(PostProcessingJobOutcome.Completed, await HandleAsync(host, PostProcessingJobTypes.AudioNormalization, song, true));

        Assert.Equal(-9.5f, host.Library.GetItem<Audio>(First).LUFS);
        var job = Assert.Single(host.Queue.Jobs);
        Assert.Equal((GetAlbum(host, "Album").Id, PostProcessingJobTypes.AudioNormalization), (job.ItemId, job.JobType));
        Assert.NotNull(job.CorrelationId);
        Assert.True(job.Priority < 30);
    }

    [Fact]
    public async Task Normalization_GainFromTheFile_IsKept()
    {
        await using var host = await CreateAsync();
        host.Options.EnableLUFSScan = true;
        var song = host.Library.GetItem<Audio>(First);
        song.NormalizationGain = 3;
        host.Library.Save(song);

        Assert.Equal(PostProcessingJobOutcome.Skipped, await HandleAsync(host, PostProcessingJobTypes.AudioNormalization, song, true));

        host.Meter.VerifyNoOtherCalls();
        Assert.Single(host.Queue.Jobs);
    }

    [Fact]
    public async Task Normalization_MeasuresAnAlbumAsAWhole()
    {
        await using var host = await CreateAsync();
        host.Options.EnableLUFSScan = true;
        SetLoudness(host, -8f, First, Second);

        Assert.Equal(PostProcessingJobOutcome.Completed, await HandleAsync(host, PostProcessingJobTypes.AudioNormalization, GetAlbum(host, "Album")));
        Assert.Equal(-8f, GetAlbum(host, "Album").LUFS);
        Assert.Equal(PostProcessingJobOutcome.Skipped, await HandleAsync(host, PostProcessingJobTypes.AudioNormalization, GetAlbum(host, "Album")));

        // As loud as its only song.
        Assert.Equal(PostProcessingJobOutcome.Skipped, await HandleAsync(host, PostProcessingJobTypes.AudioNormalization, GetAlbum(host, "Single")));
        Assert.Empty(host.Queue.Jobs);
    }

    [Theory]
    [InlineData("    I:         -10.2 LUFS", -10.2f)]
    [InlineData("    I:         -inf LUFS", null)]
    [InlineData("    I:         nan LUFS", null)]
    [InlineData("[Parsed_ebur128_0 @ 0x1] t: 1 M: -9.9 S:-120.7 I: -9.9 LUFS", null)]
    [InlineData("    Threshold: -20.4 LUFS", null)]
    public void LoudnessMeter_ReadsTheSummaryOfFfmpeg(string line, float? expected) => Assert.Equal(expected, LoudnessMeter.Parse(line));

    [Fact]
    public void LoudnessMeter_EscapesQuotes() => Assert.Equal(@"file '/Don'\''t/a.mp3'", LoudnessMeter.GetListEntry("/Don't/a.mp3"));

    private static Task<HandlerHost> CreateAsync() => HandlerHost.CreateAsync(CollectionType.music, First, Second, Single);

    private static Task<PostProcessingJobOutcome> HandleAsync(HandlerHost host, string jobType, MediaBrowser.Controller.Entities.BaseItem item, bool isFromScan = false)
        => host.HandleAsync(jobType, item, isFromScan, cancellationToken: TestContext.Current.CancellationToken);

    private static MusicAlbum GetAlbum(HandlerHost host, string name) => host.Library.GetItems().OfType<MusicAlbum>().Single(a => a.Path.EndsWith(name, StringComparison.Ordinal));

    private static void SetLoudness(HandlerHost host, float loudness, params string[] files)
    {
        var paths = files.Select(host.Library.GetPath).ToArray();
        host.Meter
            .Setup(m => m.MeasureAsync(It.Is<IReadOnlyList<string>>(p => p.Order().SequenceEqual(paths)), It.IsAny<CancellationToken>()))
            .ReturnsAsync(loudness);
    }
}
