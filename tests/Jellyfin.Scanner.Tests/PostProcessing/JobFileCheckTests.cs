using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Providers;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.PostProcessing;

/// <summary>
/// The scheduled tasks create jobs for the whole library. If the settings say that there is nothing to do, nobody has to look at the files.
/// </summary>
[Collection(ServerHostTests.Name)]
public class JobFileCheckTests
{
    private const string Film = "A (2000)/A (2000).mkv";
    private const string Song = "Artist/Album/01 - Song.mp3";

    [Theory]
    [InlineData(PostProcessingJobTypes.MediaSegments, false)]
    [InlineData(PostProcessingJobTypes.MediaSegments, true)]
    [InlineData(PostProcessingJobTypes.Subtitles, false)]
    public async Task Video_WithoutWorkInTheSettings_IsNotLookedAt(string jobType, bool hasProvider)
    {
        await using var host = await HandlerHost.CreateAsync(CollectionType.movies, Film);
        host.Encoding.EnableSubtitleExtraction = false;
        TurnOffProviders(host, hasProvider);

        Assert.Equal((PostProcessingJobOutcome.Skipped, 0), await HandleAsync(host, jobType, host.Library.GetItem<Movie>(Film)));
    }

    [Theory]
    [InlineData(PostProcessingJobTypes.MediaSegments, false)]
    [InlineData(PostProcessingJobTypes.MediaSegments, true)]
    [InlineData(PostProcessingJobTypes.Lyrics, false)]
    [InlineData(PostProcessingJobTypes.Lyrics, true)]
    [InlineData(PostProcessingJobTypes.AudioNormalization, false)]
    public async Task Song_WithoutWorkInTheSettings_IsNotLookedAt(string jobType, bool hasProvider)
    {
        await using var host = await HandlerHost.CreateAsync(CollectionType.music, Song);
        host.Options.EnableLUFSScan = false;
        TurnOffProviders(host, hasProvider);

        Assert.Equal((PostProcessingJobOutcome.Skipped, 0), await HandleAsync(host, jobType, host.Library.GetItem<Audio>(Song)));
    }

    [Theory]
    [InlineData(CollectionType.movies, Film, 1, PostProcessingJobOutcome.Completed)]
    [InlineData(CollectionType.music, Song, 1, PostProcessingJobOutcome.Completed)]
    [InlineData(CollectionType.movies, "A (2000)/VIDEO_TS/VTS_01_1.VOB", 1, PostProcessingJobOutcome.Skipped)]
    public async Task MediaSegments_LookOnceAndOnlyForFiles(CollectionType type, string file, int checks, PostProcessingJobOutcome outcome)
    {
        await using var host = await HandlerHost.CreateAsync(type, file);
        host.Segments.Setup(s => s.GetSupportedProviders(It.IsAny<BaseItem>())).Returns([("Intros", "id")]);
        var item = host.Library.GetItems().Single(i => i is Movie or Audio);

        Assert.Equal((outcome, checks), await HandleAsync(host, PostProcessingJobTypes.MediaSegments, item));
    }

    // The images from before are removed then, so the settings alone do not tell that there is nothing to do.
    [Theory]
    [InlineData(PostProcessingJobTypes.ChapterImages)]
    [InlineData(PostProcessingJobTypes.Trickplay)]
    public async Task ImagesThatAreTurnedOff_AreStillLookedFor(string jobType)
    {
        await using var host = await HandlerHost.CreateAsync(CollectionType.movies, Film);
        host.Options.EnableChapterImageExtraction = false;
        host.Options.EnableTrickplayImageExtraction = false;
        var movie = host.Library.LibraryManager.GetItemById<Movie>(host.Library.GetItem<Movie>(Film).Id)!;
        movie.RunTimeTicks = TimeSpan.TicksPerHour;

        Assert.Equal(1, (await HandleAsync(host, jobType, movie)).Checks);
    }

    private static void TurnOffProviders(HandlerHost host, bool hasProvider)
    {
        host.Segments.Setup(s => s.GetSupportedProviders(It.IsAny<BaseItem>())).Returns(hasProvider ? [("Off", "id")] : []);
        host.Lyrics.Setup(l => l.GetSupportedProviders(It.IsAny<BaseItem>())).Returns(hasProvider ? [new LyricProviderInfo { Name = "Off", Id = "id" }] : []);
        host.Options.DisabledMediaSegmentProviders = ["off"];
        host.Options.DisabledLyricFetchers = ["off"];
    }

    private static async Task<(PostProcessingJobOutcome Outcome, int Checks)> HandleAsync(HandlerHost host, string jobType, BaseItem item)
    {
        var checks = new ConcurrentQueue<string>();
        host.Library.FileSystem.Checking = checks.Enqueue;
        var outcome = await host.HandleAsync(jobType, item);
        return (outcome, checks.Count(p => p == item.Path));
    }
}
