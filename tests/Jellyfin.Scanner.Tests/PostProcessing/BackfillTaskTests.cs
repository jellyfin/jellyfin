using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Emby.Server.Implementations.ScheduledTasks.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.MediaEncoding.Hls.ScheduledTasks;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.Tasks;
using MediaBrowser.Providers.Lyric;
using MediaBrowser.Providers.MediaInfo;
using MediaBrowser.Providers.Trickplay;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.PostProcessing;

/// <summary>
/// The scheduled tasks only queue jobs, for everything that is in the library.
/// </summary>
[Collection(LegacyScannerTests.Name)]
public class BackfillTaskTests
{
    private static readonly string[] _movies = ["A (2000)/A (2000).mkv", "A (2000)/trailers/Trailer.mkv", "B (2000)/B (2000).mkv"];
    private static readonly string[] _songs = ["Artist/Album/01 - First.mp3", "Artist/Album/02 - Second.mp3"];

    [Fact]
    public async Task ChapterImages_AreQueuedForAllVideos()
    {
        await using var host = await HandlerHost.CreateAsync(CollectionType.movies, _movies);
        var jobs = await RunAsync(host, new ChapterImagesTask(host.Library.LibraryManager, host.Queue, Mock.Of<ILocalizationManager>()));
        Check(host, jobs, PostProcessingJobTypes.ChapterImages, _movies);
    }

    [Fact]
    public async Task Trickplay_IsQueuedForAllVideos()
    {
        await using var host = await HandlerHost.CreateAsync(CollectionType.movies, _movies);
        var jobs = await RunAsync(host, new TrickplayImagesTask(host.Library.LibraryManager, host.Queue, Mock.Of<ILocalizationManager>()));
        Check(host, jobs, PostProcessingJobTypes.Trickplay, _movies);
    }

    [Fact]
    public async Task Keyframes_AreQueuedForMovies()
    {
        await using var host = await HandlerHost.CreateAsync(CollectionType.movies, _movies);
        var jobs = await RunAsync(host, new KeyframeExtractionScheduledTask(Mock.Of<ILocalizationManager>(), host.Library.LibraryManager, host.Queue));
        Check(host, jobs, PostProcessingJobTypes.Keyframes, _movies[0], _movies[2]);
    }

    [Fact]
    public async Task MediaSegments_AreQueuedForMoviesAndSongs()
    {
        await using (var host = await HandlerHost.CreateAsync(CollectionType.movies, _movies))
        {
            var jobs = await RunAsync(host, new MediaSegmentExtractionTask(host.Library.LibraryManager, host.Queue, Mock.Of<ILocalizationManager>()));
            Check(host, jobs, PostProcessingJobTypes.MediaSegments, _movies[0], _movies[2]);
        }

        await using (var host = await HandlerHost.CreateAsync(CollectionType.music, _songs))
        {
            var jobs = await RunAsync(host, new MediaSegmentExtractionTask(host.Library.LibraryManager, host.Queue, Mock.Of<ILocalizationManager>()));
            Check(host, jobs, PostProcessingJobTypes.MediaSegments, _songs);
        }
    }

    [Fact]
    public async Task Subtitles_AreQueuedIfTheLibraryWantsThem()
    {
        await using var host = await HandlerHost.CreateAsync(CollectionType.movies, _movies);
        var provider = Mock.Of<ISubtitleProvider>(p => p.Name == "Provider");
        var task = new SubtitleScheduledTask(host.Library.LibraryManager, host.Queue, host.Library.GetService<ILocalizationManager>(), [provider]);
        Assert.Empty(await RunAsync(host, task));

        host.Options.SubtitleDownloadLanguages = ["ger", "fre"];
        host.Options.DisabledSubtitleFetchers = ["Provider"];
        Assert.Empty(await RunAsync(host, task));

        host.Options.DisabledSubtitleFetchers = [];
        Check(host, await RunAsync(host, task), PostProcessingJobTypes.Subtitles, _movies[0], _movies[2]);
    }

    [Fact]
    public async Task Lyrics_AreQueuedForSongs()
    {
        await using var host = await HandlerHost.CreateAsync(CollectionType.music, _songs);
        var jobs = await RunAsync(host, new LyricScheduledTask(host.Library.LibraryManager, host.Queue, Mock.Of<ILocalizationManager>()));
        Check(host, jobs, PostProcessingJobTypes.Lyrics, _songs);
    }

    [Fact]
    public async Task Normalization_IsQueuedForSongsAndAlbumsThatMissIt()
    {
        await using var host = await HandlerHost.CreateAsync(CollectionType.music, _songs);
        var task = new AudioNormalizationTask(host.Library.LibraryManager, host.Queue, Mock.Of<ILocalizationManager>());
        Assert.Empty(await RunAsync(host, task));

        host.Options.EnableLUFSScan = true;
        Check(host, await RunAsync(host, task), PostProcessingJobTypes.AudioNormalization, [.. _songs, "Artist/Album"]);

        var song = host.Library.GetItem<Audio>(_songs[0]);
        song.LUFS = -10;
        var album = host.Library.GetItem<MusicAlbum>("Artist/Album");
        album.NormalizationGain = 1;
        host.Library.Save(song, album);
        Check(host, await RunAsync(host, task), PostProcessingJobTypes.AudioNormalization, _songs[1]);
    }

    [Fact]
    public async Task Backfill_QueuesInPartsAndReportsProgress()
    {
        var queue = new Mock<IPostProcessingQueue>();
        var parts = new List<int>();
        queue.Setup(q => q.EnqueueAsync(It.IsAny<IReadOnlyCollection<PostProcessingJob>>(), TestContext.Current.CancellationToken))
            .Callback((IReadOnlyCollection<PostProcessingJob> jobs, System.Threading.CancellationToken _) => parts.Add(jobs.Count));
        var progress = new SynchronousProgress();

        await queue.Object.BackfillAsync("Type", Enumerable.Range(0, 1250).Select(_ => Guid.NewGuid()).ToList(), progress, -3, TestContext.Current.CancellationToken);
        Assert.Equal([500, 500, 250], parts);
        Assert.Equal([40, 80, 100, 100], progress.Values);

        progress.Values.Clear();
        await queue.Object.BackfillAsync("Type", [], progress, -3, TestContext.Current.CancellationToken);
        Assert.Equal([100], progress.Values);
    }

    private static async Task<IReadOnlyList<PostProcessingJob>> RunAsync(HandlerHost host, IScheduledTask task)
    {
        host.Queue.Jobs.Clear();
        await task.ExecuteAsync(new SynchronousProgress(), TestContext.Current.CancellationToken);
        return host.Queue.Jobs;
    }

    private static void Check(HandlerHost host, IReadOnlyList<PostProcessingJob> jobs, string jobType, params string[] files)
    {
        Assert.Equal(
            files.Select(host.Library.GetPath).Order(),
            jobs.Select(j => host.Library.LibraryManager.GetItemById(j.ItemId)!.Path).Order());
        Assert.All(jobs, j =>
        {
            Assert.Equal(jobType, j.JobType);
            Assert.True(j.IgnoresSchedule);
            Assert.Null(j.CorrelationId);
            Assert.Equal(jobType switch { PostProcessingJobTypes.Trickplay => -20, PostProcessingJobTypes.AudioNormalization => -10, _ => 0 }, j.Priority);
        });
    }

    private sealed class SynchronousProgress : IProgress<double>
    {
        public List<double> Values { get; } = [];

        public void Report(double value) => Values.Add(value);
    }
}
