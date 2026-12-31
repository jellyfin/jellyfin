using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Scanner.PostProcessing.Queue;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Persistence;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.PostProcessing;

/// <summary>
/// What a scan leaves in the queue.
/// </summary>
[Collection(ServerHostTests.Name)]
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
    public async Task WorkThatTheLibraryWantsWithTheScan_IsNotLimitedToTheTimeOfTheTask()
    {
        // It is always the time of the tasks, but it can be over before the scan is.
        var trigger = new TaskTriggerInfo { Type = TaskTriggerInfoType.DailyTrigger, TimeOfDayTicks = 0, MaxRuntimeTicks = TimeSpan.FromDays(2).Ticks };
        await using var host = await PersistenceHost.CreateAsync(CreateLibrary(A), s => s.AddSingleton(CreateTasks(trigger)));
        host.LibraryManager.GetLibraryOptions(host.LibraryManager.GetItemById(host.LibraryId)!).ExtractChapterImagesDuringLibraryScan = true;
        await host.ScanAsync();

        var jobs = GetJobs(host);
        Assert.Equal(5, jobs.Count);
        Assert.Equal([PostProcessingJobTypes.ChapterImages], jobs.Where(j => j.IgnoresSchedule).Select(j => j.JobType));
    }

    /// <summary>
    /// "Replace existing trickplay images", which is only possible together with a full refresh.
    /// </summary>
    /// <param name="mode">How metadata is refreshed.</param>
    /// <param name="isWanted">Whether trickplay images are made again.</param>
    /// <param name="isWantedWithScan">Whether the library does not wait for the time of the task.</param>
    /// <param name="hasJobs">Whether there are jobs for it.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData(MetadataRefreshMode.FullRefresh, true, false, true)]
    [InlineData(MetadataRefreshMode.FullRefresh, true, true, true)]
    [InlineData(MetadataRefreshMode.FullRefresh, false, true, false)]
    [InlineData(MetadataRefreshMode.Default, true, true, false)]
    public async Task RefreshOfAnItem_ReplacesTrickplayImagesIfAskedFor(MetadataRefreshMode mode, bool isWanted, bool isWantedWithScan, bool hasJobs)
    {
        const string Version = "A (2000)/A (2000) - 720p.mkv";
        await using var host = await PersistenceHost.CreateAsync(CreateLibrary(A, Version, "A (2000)/A (2000)-trailer.mkv", B));
        host.LibraryManager.GetLibraryOptions(host.LibraryManager.GetItemById(host.LibraryId)!).ExtractTrickplayImagesDuringLibraryScan = isWantedWithScan;
        await host.ScanAsync();
        await using (var context = host.CreateDbContext())
        {
            await context.PostProcessingJobs.ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        }

        await host.ScanAsync(new ScanRequest
        {
            Mode = ScanMode.EnrichMetadata,
            ItemIds = [host.GetItem<Movie>(A).Id],
            RefreshOptions = new ScanRefreshOptions { MetadataRefreshMode = mode, RegenerateTrickplay = isWanted }
        });

        var jobs = GetJobs(host);
        Assert.Equal(
            hasJobs ? new[] { host.GetItem<Movie>(A).Id, host.GetItem<Movie>(Version).Id }.Order() : [],
            jobs.Select(j => j.ItemId).Order());
        Assert.All(jobs, j => Assert.Equal((PostProcessingJobTypes.Trickplay, true, isWantedWithScan), (j.JobType, j.ReplaceExisting, j.IgnoresSchedule)));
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

        var (result, queued) = await ScanAsync(host);

        Assert.Equal(ScanStatus.Completed, result.Status);
        Assert.All(host.Plans.Results, r => Assert.Equal((true, 0), (r.Committed, r.QueuedJobs)));
        host.GetItem<Movie>(A);
        Assert.Single(host.Errors);
        Assert.Equal((5, 0), (host.Plans.Results.Sum(r => r.Plan.FollowUpJobs.Count), queued));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task JobsOfTasksWithoutTriggers_AreNotCounted(bool chapterImagesWithScan)
    {
        // Without a trigger the tasks only run when somebody starts them, so the queue keeps nothing of them.
        await using var host = await PersistenceHost.CreateAsync(CreateLibrary(A), s => s.AddSingleton(CreateTasks()));
        host.LibraryManager.GetLibraryOptions(host.LibraryManager.GetItemById(host.LibraryId)!).ExtractChapterImagesDuringLibraryScan = chapterImagesWithScan;

        var (_, queued) = await ScanAsync(host);

        var stored = GetJobs(host).Select(j => j.JobType).ToList();
        Assert.Equal(chapterImagesWithScan ? [PostProcessingJobTypes.ChapterImages] : [], stored);
        Assert.Equal((5, stored.Count), (host.Plans.Results.Sum(r => r.Plan.FollowUpJobs.Count), queued));
    }

    // The scan, and how many post-processing jobs its progress said were queued.
    private static async Task<(ScanResult Result, int Queued)> ScanAsync(PersistenceHost host)
    {
        var queued = 0;
        host.Scanner.ProgressChanged += (_, e) => queued = e.Progress.QueuedForPostProcessing;
        var result = await host.Scanner.RunAsync(new ScanRequest(), null, TestContext.Current.CancellationToken);
        return (result, queued);
    }

    // All tasks that have jobs, each with the same triggers.
    private static ITaskManager CreateTasks(params TaskTriggerInfo[] triggers)
    {
        var tasks = JobSchedule.TaskKeys.Values.Select(key =>
        {
            var worker = new Mock<IScheduledTaskWorker>();
            worker.Setup(w => w.ScheduledTask).Returns(Mock.Of<IScheduledTask>(t => t.Key == key));
            worker.Setup(w => w.Triggers).Returns(triggers);
            return worker.Object;
        }).ToArray();
        return Mock.Of<ITaskManager>(t => t.ScheduledTasks == tasks);
    }

    private static FixtureLibrary CreateLibrary(params string[] files) => new("Movies", CollectionType.movies, string.Join('\n', files));

    private static List<PostProcessingJobEntity> GetJobs(PersistenceHost host)
    {
        using var context = host.CreateDbContext();
        return context.PostProcessingJobs.AsNoTracking().OrderBy(j => j.Id).ToList();
    }
}
