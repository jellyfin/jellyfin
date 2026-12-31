using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Jellyfin.Scanner.Tests.PostProcessing;

/// <summary>
/// What the queue stores and when the worker runs it.
/// </summary>
public class QueueTests
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(20);

    private static readonly TaskTriggerInfo _nightly = new()
    {
        Type = TaskTriggerInfoType.DailyTrigger,
        TimeOfDayTicks = TimeSpan.FromHours(2).Ticks,
        MaxRuntimeTicks = TimeSpan.FromHours(4).Ticks
    };

    [Fact]
    public async Task Job_RunsOnceAndIsGone()
    {
        await using var host = new QueueHost();
        var item = host.AddItem();
        var scan = Guid.NewGuid();

        await host.EnqueueAsync(item, priority: 7, scan: scan);
        Assert.Equal(1, await host.Queue.GetPendingCountAsync(null, TestContext.Current.CancellationToken));
        await host.RunAsync();

        var job = Assert.Single(host.Handlers[0].Jobs);
        Assert.Equal(item, job.ItemId);
        Assert.Equal(7, job.Priority);
        Assert.Equal(1, job.Attempts);
        Assert.Equal(scan, job.CorrelationId);
        Assert.Empty(host.GetStored());
        Assert.Equal(0, await host.Queue.GetPendingCountAsync(null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Restart_ContinuesWithWhatWasWaitingAndWhatWasRunning()
    {
        await using var host = new QueueHost();
        var running = host.AddItem();
        var waiting = host.AddItem();
        await host.EnqueueAsync(running, priority: 1);
        await host.EnqueueAsync(waiting);
        host.Handlers[0].Handle = (_, _) => new TaskCompletionSource<PostProcessingJobOutcome>().Task;
        await host.Worker.StartReadyJobsAsync(TestContext.Current.CancellationToken);
        Assert.Equal([PostProcessingJobState.Pending, PostProcessingJobState.Running], host.GetStored().Select(j => j.State).Order());

        // The server was killed.
        host.Handlers[0] = new FakeHandler(QueueHost.AnyType);
        host.Start();
        await host.RunAsync();

        Assert.Equal([running, waiting], host.Handlers[0].Jobs.Select(j => j.ItemId));
        Assert.Equal([2, 1], host.Handlers[0].Jobs.Select(j => j.Attempts));
        Assert.Empty(host.GetStored());
    }

    // The first scan of a large library leaves several jobs for each item, and after each job the next one is looked for.
    [Fact]
    public async Task NextJob_IsFoundWithoutReadingAll()
    {
        await using var host = new QueueHost();
        await host.EnqueueAsync(host.AddItem());
        await host.RunAsync();

        // The values do not matter for how the database looks for it.
        var query = Regex.Replace(host.Queries.Queries.First(q => q.Contains("ORDER BY", StringComparison.Ordinal) && q.Contains("\"PostProcessingJobs\"", StringComparison.Ordinal)), "@\\w+", "NULL");
        using var context = host.CreateDbContext();
        await context.Database.OpenConnectionAsync(TestContext.Current.CancellationToken);
        using var command = context.Database.GetDbConnection().CreateCommand();
#pragma warning disable CA2100 // This is what the server itself has just sent.
        command.CommandText = "EXPLAIN QUERY PLAN " + query;
#pragma warning restore CA2100
        using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var plan = new List<string>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            plan.Add(reader.GetString(3));
        }

        Assert.Contains(plan, l => l.Contains("USING INDEX IX_PostProcessingJobs", StringComparison.Ordinal));
        Assert.DoesNotContain(plan, l => l.Contains("TEMP B-TREE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task JobThatTakesTheServerDown_IsGivenUp()
    {
        await using var host = new QueueHost();
        await host.EnqueueAsync(host.AddItem(), priority: 1);
        await host.EnqueueAsync(host.AddItem());
        await using (var context = host.CreateDbContext())
        {
            await context.PostProcessingJobs.Where(j => j.Priority == 1).ExecuteUpdateAsync(
                s => s.SetProperty(j => j.State, PostProcessingJobState.Running).SetProperty(j => j.Attempts, 5),
                TestContext.Current.CancellationToken);
        }

        await host.RunAsync();

        Assert.Equal(0, Assert.Single(host.Handlers[0].Jobs).Priority);
        Assert.Equal(PostProcessingJobState.Abandoned, Assert.Single(host.GetStored()).State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedJob_IsTriedAgainLaterAndLaterUntilItIsGivenUp(bool throws)
    {
        await using var host = new QueueHost();
        await host.EnqueueAsync(host.AddItem());
        host.Handlers[0].Handle = (_, _) => throws ? throw new InvalidOperationException("Broken") : Task.FromResult(PostProcessingJobOutcome.Retry);
        await host.RunAsync();

        var attempts = 1;
        foreach (var minutes in new[] { 5, 20, 80, 320 })
        {
            Assert.Equal(attempts, host.Handlers[0].Jobs.Count);
            Assert.Equal(PostProcessingJobState.Failed, Assert.Single(host.GetStored()).State);
            Assert.Equal(1, await host.Queue.GetPendingCountAsync(QueueHost.AnyType, TestContext.Current.CancellationToken));

            host.Clock.Advance(TimeSpan.FromMinutes(minutes) - TimeSpan.FromSeconds(1));
            await host.RunAsync();
            Assert.Equal(attempts, host.Handlers[0].Jobs.Count);

            host.Clock.Advance(TimeSpan.FromSeconds(1));
            await host.RunAsync();
            Assert.Equal(++attempts, host.Handlers[0].Jobs.Count);
        }

        host.Clock.Advance(TimeSpan.FromDays(30));
        await host.RunAsync();
        Assert.Equal(5, host.Handlers[0].Jobs.Count);
        Assert.Equal(PostProcessingJobState.Abandoned, Assert.Single(host.GetStored()).State);
        Assert.Equal(0, await host.Queue.GetPendingCountAsync(null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AbandonedJob_ComesBackWhenTheFileChangesOrAfterSomeDays()
    {
        await using var host = new QueueHost();
        var item = host.AddItem();
        await host.EnqueueAsync(item);
        host.Handlers[0].Handle = (_, _) => Task.FromResult(PostProcessingJobOutcome.Failed);
        await host.RunAsync();
        Assert.Equal(PostProcessingJobState.Abandoned, Assert.Single(host.GetStored()).State);

        host.Clock.Advance(TimeSpan.FromDays(6));
        Assert.Equal(0, await host.EnqueueAsync(item, ignoresSchedule: true));
        await host.RunAsync();
        Assert.Single(host.Handlers[0].Jobs);

        Assert.Equal(1, await host.EnqueueAsync(item, scan: Guid.NewGuid()));
        await host.RunAsync();
        Assert.Equal(2, host.Handlers[0].Jobs.Count);
        Assert.Equal(1, host.Handlers[0].Jobs[1].Attempts);

        host.Clock.Advance(TimeSpan.FromDays(7));
        Assert.Equal(1, await host.EnqueueAsync(item, ignoresSchedule: true));
        await host.RunAsync();
        Assert.Equal(3, host.Handlers[0].Jobs.Count);
    }

    [Fact]
    public async Task ScanOfChangedFile_DoesNotWaitForTheBackoff()
    {
        await using var host = new QueueHost();
        var item = host.AddItem();
        await host.EnqueueAsync(item);
        host.Handlers[0].Handle = (_, _) => Task.FromResult(PostProcessingJobOutcome.Retry);
        await host.RunAsync();

        // A backfill does not know of a change, so it has to wait.
        await host.EnqueueAsync(item, ignoresSchedule: true);
        await host.RunAsync();
        Assert.Single(host.Handlers[0].Jobs);

        await host.EnqueueAsync(item, scan: Guid.NewGuid());
        await host.RunAsync();
        Assert.Equal(2, host.Handlers[0].Jobs.Count);
    }

    [Fact]
    public async Task Enqueue_CountsTheJobsThatWait()
    {
        await using var host = new QueueHost();
        host.AddHandler(new FakeHandler(PostProcessingJobTypes.Trickplay));
        host.SetTask(PostProcessingJobTypes.Trickplay);
        var item = host.AddItem();
        var waiting = host.AddItem();
        await host.EnqueueAsync(waiting);

        // The same job twice, one that was waiting, one of an item that does not exist and one of a task that only runs when started.
        Assert.Equal(
            2,
            await host.Queue.EnqueueAsync(
                [
                    new PostProcessingJob { ItemId = item, JobType = QueueHost.AnyType },
                    new PostProcessingJob { ItemId = item, JobType = QueueHost.AnyType, Priority = 1 },
                    new PostProcessingJob { ItemId = waiting, JobType = QueueHost.AnyType },
                    new PostProcessingJob { ItemId = Guid.NewGuid(), JobType = QueueHost.AnyType },
                    new PostProcessingJob { ItemId = item, JobType = PostProcessingJobTypes.Trickplay }
                ],
                TestContext.Current.CancellationToken));
        Assert.Equal(1, await host.EnqueueAsync(item, PostProcessingJobTypes.Trickplay, ignoresSchedule: true));
        Assert.Equal(0, await host.Queue.EnqueueAsync([new PostProcessingJob { ItemId = item, JobType = PostProcessingJobTypes.Trickplay }], TestContext.Current.CancellationToken));
        Assert.Equal(3, await host.Queue.GetPendingCountAsync(null, TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// The job can wait for days, and until then the same one can be added again without that wish.
    /// </summary>
    /// <param name="first">Whether the first job replaces what is there.</param>
    /// <param name="second">Whether the second job does.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task ReplaceExisting_StaysUntilTheJobIsDone(bool first, bool second)
    {
        await using var host = new QueueHost();
        var item = host.AddItem();

        await host.EnqueueAsync(item, scan: Guid.NewGuid(), replaceExisting: first);
        await host.EnqueueAsync(item, scan: Guid.NewGuid(), replaceExisting: second);
        await host.RunAsync();
        await host.EnqueueAsync(item);
        await host.RunAsync();

        Assert.Equal([first || second, false], host.Handlers[0].Jobs.Select(j => j.ReplaceExisting));
    }

    [Fact]
    public async Task SameItemAndType_IsStoredOnceWithTheHighestPriority()
    {
        await using var host = new QueueHost();
        host.AddHandler(new FakeHandler("Other"));
        var item = host.AddItem();

        await host.Queue.EnqueueAsync(
            [
                new PostProcessingJob { ItemId = item, JobType = QueueHost.AnyType, Priority = 3 },
                new PostProcessingJob { ItemId = item, JobType = QueueHost.AnyType, Priority = 5 },
                new PostProcessingJob { ItemId = item, JobType = "Other" }
            ],
            TestContext.Current.CancellationToken);
        await host.EnqueueAsync(item, priority: 1);

        Assert.Equal([(QueueHost.AnyType, 5), ("Other", 0)], host.GetStored().Select(j => (j.JobType, j.Priority)).Order());
        Assert.Equal(2, await host.Queue.GetPendingCountAsync(null, TestContext.Current.CancellationToken));
        Assert.Equal(1, await host.Queue.GetPendingCountAsync("Other", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task FileChangesWhileItsJobRuns_JobRunsAgain()
    {
        await using var host = new QueueHost();
        var item = host.AddItem();
        await host.EnqueueAsync(item);
        host.Options.PostProcessingMaxDegreeOfParallelism = 2;
        host.Options.PostProcessingJobLimits = [new() { JobType = QueueHost.AnyType, MaxDegreeOfParallelism = 2 }];
        var first = new TaskCompletionSource<PostProcessingJobOutcome>();
        host.Handlers[0].Handle = (_, _) => host.Handlers[0].Jobs.Count == 1 ? first.Task : Task.FromResult(PostProcessingJobOutcome.Completed);
        await host.Worker.StartReadyJobsAsync(TestContext.Current.CancellationToken);

        var scan = Guid.NewGuid();
        await host.EnqueueAsync(item, scan: scan);
        await host.Worker.StartReadyJobsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, await host.Queue.GetPendingCountAsync(null, TestContext.Current.CancellationToken));
        Assert.True(host.Handlers[0].Jobs.Count <= 1);

        first.SetResult(PostProcessingJobOutcome.Completed);
        await host.Worker.WaitForRunningJobsAsync();
        await host.RunAsync();

        Assert.Equal(2, host.Handlers[0].Jobs.Count);
        Assert.Equal(scan, host.Handlers[0].Jobs[1].CorrelationId);
        Assert.Empty(host.GetStored());
    }

    [Fact]
    public async Task HigherPriorityAndOlderJobs_RunFirst()
    {
        await using var host = new QueueHost();
        var items = Enumerable.Range(0, 4).Select(_ => host.AddItem()).ToArray();
        await host.EnqueueAsync(items[0], priority: 1);
        host.Clock.Advance(TimeSpan.FromSeconds(1));
        await host.EnqueueAsync(items[1], priority: 2);
        host.Clock.Advance(TimeSpan.FromSeconds(1));
        await host.EnqueueAsync(items[2], priority: 2);
        await host.EnqueueAsync(items[3], priority: 3);

        await host.RunAsync();

        Assert.Equal([items[3], items[1], items[2], items[0]], host.Handlers[0].Jobs.Select(j => j.ItemId));
    }

    [Fact]
    public async Task Limits_ApplyToAllJobsAndToEachType()
    {
        await using var host = new QueueHost();
        host.AddHandler(new FakeHandler("Other"));
        host.Options.PostProcessingMaxDegreeOfParallelism = 4;
        host.Options.PostProcessingJobLimits = [new PostProcessingJobLimit { JobType = QueueHost.AnyType, MaxDegreeOfParallelism = 2 }];
        for (var i = 0; i < 5; i++)
        {
            await host.EnqueueAsync(host.AddItem(), priority: 1);
            await host.EnqueueAsync(host.AddItem(), "Other");
        }

        using var started = new SemaphoreSlim(0);
        using var release = new SemaphoreSlim(0);
        foreach (var handler in host.Handlers)
        {
            handler.Handle = async (_, cancellationToken) =>
            {
                started.Release();
                await release.WaitAsync(cancellationToken);
                return PostProcessingJobOutcome.Completed;
            };
        }

        await host.Worker.StartReadyJobsAsync(TestContext.Current.CancellationToken);
        await WaitAsync(started, 3);
        Assert.Equal([2, 1], host.Handlers.Select(h => h.Jobs.Count));

        // Raising the limit of the type is not enough if it is over the limit of all of them.
        host.Options.PostProcessingJobLimits = [new() { JobType = QueueHost.AnyType, MaxDegreeOfParallelism = 2 }, new() { JobType = "Other", MaxDegreeOfParallelism = 9 }];
        await host.Worker.StartReadyJobsAsync(TestContext.Current.CancellationToken);
        await WaitAsync(started, 1);
        Assert.Equal([2, 2], host.Handlers.Select(h => h.Jobs.Count));

        release.Release(100);
        await host.Worker.WaitForRunningJobsAsync();
        await host.RunAsync();
        Assert.Equal([5, 5], host.Handlers.Select(h => h.Jobs.Count));
    }

    [Fact]
    public async Task NothingStartsDuringAScan()
    {
        await using var host = new QueueHost();
        host.Scanner.Setup(s => s.IsScanRunning).Returns(true);
        await host.EnqueueAsync(host.AddItem());

        await host.RunAsync();
        Assert.Empty(host.Handlers[0].Jobs);

        host.Scanner.Setup(s => s.IsScanRunning).Returns(false);
        await host.RunAsync();
        Assert.Single(host.Handlers[0].Jobs);
    }

    // The limit is never reached, so all of them could start one after the other.
    [Fact]
    public async Task ScanThatStartsBetweenTwoJobs_StopsTheNextOne()
    {
        await using var host = new QueueHost();
        AllowAtOnce(host, 8);
        for (var i = 0; i < 4; i++)
        {
            await host.EnqueueAsync(host.AddItem());
        }

        var (claimed, isScanning) = (0, false);
        host.Scanner.Setup(s => s.IsScanRunning).Returns(() => isScanning);
        host.OnClaim = () => isScanning = ++claimed == 2;

        await host.RunAsync();
        Assert.Equal(2, host.Handlers[0].Jobs.Count);
        Assert.Equal(2, host.GetStored().Count);

        isScanning = false;
        await host.RunAsync();
        Assert.Equal(4, host.Handlers[0].Jobs.Count);
        Assert.Empty(host.GetStored());
    }

    [Fact]
    public async Task TaskWithTimeLimit_JobsRunOnlyInThatTime()
    {
        await using var host = new QueueHost();
        var handler = new FakeHandler(PostProcessingJobTypes.ChapterImages);
        host.AddHandler(handler);
        host.SetTask(handler.JobType, _nightly);
        await host.EnqueueAsync(host.AddItem(), handler.JobType, priority: 1, scan: Guid.NewGuid());
        await host.EnqueueAsync(host.AddItem(), handler.JobType, scan: Guid.NewGuid());

        await host.RunAsync();
        Assert.Empty(handler.Jobs);

        // 02:30. The first job is still running when the time is over.
        host.Clock.Advance(TimeSpan.FromHours(14.5));
        handler.Handle = async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return PostProcessingJobOutcome.Completed;
        };
        await host.Worker.StartReadyJobsAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, host.GetStored().Count(j => j.State == PostProcessingJobState.Running));
        await WaitUntilAsync(() => handler.Jobs.Count == 1);
        host.Clock.Advance(TimeSpan.FromHours(3.5));
        await host.Worker.WaitForRunningJobsAsync().WaitAsync(_timeout, TestContext.Current.CancellationToken);
        await host.RunAsync();

        Assert.Single(handler.Jobs);
        Assert.All(host.GetStored(), j => Assert.Equal((PostProcessingJobState.Pending, 0), (j.State, j.Attempts)));

        // The next night.
        handler.Handle = (_, _) => Task.FromResult(PostProcessingJobOutcome.Completed);
        host.Clock.Advance(TimeSpan.FromHours(20));
        await host.RunAsync();
        Assert.Equal(3, handler.Jobs.Count);
        Assert.Empty(host.GetStored());
    }

    [Fact]
    public async Task StartedTask_RunsItsJobsAtAnyTime()
    {
        await using var host = new QueueHost();
        var handler = new FakeHandler(PostProcessingJobTypes.ChapterImages);
        host.AddHandler(handler);
        host.SetTask(handler.JobType, _nightly);
        var waiting = host.AddItem();
        var other = host.AddItem();
        await host.EnqueueAsync(waiting, handler.JobType, scan: Guid.NewGuid());
        await host.EnqueueAsync(other, handler.JobType, scan: Guid.NewGuid());

        // Also releases the jobs that are there already.
        await host.EnqueueAsync(waiting, handler.JobType, ignoresSchedule: true);
        await host.RunAsync();

        Assert.Equal(waiting, Assert.Single(handler.Jobs).ItemId);
        Assert.Equal(other, Assert.Single(host.GetStored()).ItemId);
    }

    [Fact]
    public async Task TaskStartedByItsTrigger_StopsWhenTheTimeIsOver()
    {
        await using var host = new QueueHost();
        var handler = new FakeHandler(PostProcessingJobTypes.ChapterImages);
        host.AddHandler(handler);
        host.SetTask(handler.JobType, _nightly);

        // A timer that fires a little early.
        host.Clock.Advance(TimeSpan.FromHours(14) - TimeSpan.FromMilliseconds(20));
        await host.EnqueueAsync(host.AddItem(), handler.JobType, ignoresSchedule: true);
        host.Clock.Advance(TimeSpan.FromHours(5));

        await host.RunAsync();
        Assert.Empty(handler.Jobs);
        Assert.Single(host.GetStored());
    }

    // The library wants the work with the scan. The time of the task is from 02:00 to 06:00, and the scan ends 2 minutes later.
    [Theory]
    [InlineData("05:59", false)]
    [InlineData("06:01", false)]
    [InlineData("05:59", true)]
    public async Task WorkThatIsWantedWithTheScan_DoesNotWaitForTheNextTime(string foundAt, bool isWaitingForTask)
    {
        await using var host = new QueueHost(new ManualClock(new DateTime(2026, 6, 10, 0, 0, 0, DateTimeKind.Utc) + TimeSpan.Parse(foundAt, CultureInfo.InvariantCulture)));
        var handler = new FakeHandler(PostProcessingJobTypes.ChapterImages);
        host.AddHandler(handler);
        host.SetTask(handler.JobType, _nightly);
        host.Scanner.Setup(s => s.IsScanRunning).Returns(true);
        var item = host.AddItem();
        var other = host.AddItem();
        if (isWaitingForTask)
        {
            await host.EnqueueAsync(item, handler.JobType, ignoresSchedule: true);
        }

        await host.EnqueueAsync(item, handler.JobType, ignoresSchedule: true, scan: Guid.NewGuid());
        await host.EnqueueAsync(other, handler.JobType, scan: Guid.NewGuid());
        host.Clock.Advance(TimeSpan.FromMinutes(2));
        host.Scanner.Setup(s => s.IsScanRunning).Returns(false);
        await host.RunAsync();

        // The other one is in a library that leaves it to the task.
        Assert.Equal(item, Assert.Single(handler.Jobs).ItemId);
        Assert.Equal(other, Assert.Single(host.GetStored()).ItemId);
    }

    [Fact]
    public async Task WorkThatIsWantedWithTheScan_IsNotStoppedWhenTheTimeIsOver()
    {
        await using var host = new QueueHost(new ManualClock(new DateTime(2026, 6, 10, 5, 0, 0, DateTimeKind.Utc)));
        var handler = new FakeHandler(PostProcessingJobTypes.ChapterImages);
        host.AddHandler(handler);
        host.SetTask(handler.JobType, _nightly);
        await host.EnqueueAsync(host.AddItem(), handler.JobType, ignoresSchedule: true, scan: Guid.NewGuid());
        var canEnd = new TaskCompletionSource();
        handler.Handle = async (_, cancellationToken) =>
        {
            await canEnd.Task.WaitAsync(cancellationToken);
            return PostProcessingJobOutcome.Completed;
        };

        await host.Worker.StartReadyJobsAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => handler.Jobs.Count == 1);
        host.Clock.Advance(TimeSpan.FromHours(2));
        canEnd.SetResult();
        await host.Worker.WaitForRunningJobsAsync().WaitAsync(_timeout, TestContext.Current.CancellationToken);
        Assert.Empty(host.GetStored());
    }

    // The clocks in New York were set back at 06:00 UTC. The task starts at 02:00 and has 4 hours.
    [Theory]
    [InlineData("2026-11-01T06:00Z", true)]
    [InlineData("2026-11-01T07:00Z", false)]
    public async Task ClocksAreSetBack_JobsStopWhenTheTimeIsOver(string startedAt, bool isStartedByTrigger)
    {
        var start = DateTimeOffset.Parse(startedAt, CultureInfo.InvariantCulture).UtcDateTime;
        await using var host = new QueueHost(new ManualClock(start, TimeZoneInfo.FindSystemTimeZoneById("America/New_York")));
        var handler = new FakeHandler(PostProcessingJobTypes.ChapterImages);
        host.AddHandler(handler);
        host.SetTask(handler.JobType, _nightly);
        await host.EnqueueAsync(host.AddItem(), handler.JobType, ignoresSchedule: isStartedByTrigger, scan: isStartedByTrigger ? null : Guid.NewGuid());

        host.Clock.Advance(TimeSpan.FromHours(5));
        await host.RunAsync();
        Assert.Empty(handler.Jobs);
        Assert.Single(host.GetStored());
    }

    /// <summary>
    /// The time can end while a job that was found in it is claimed. The job then waits for the next time.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task TimeEndsWhileJobIsClaimed_JobWaitsForTheNextTime()
    {
        await using var host = new QueueHost();
        var handler = new FakeHandler(PostProcessingJobTypes.Trickplay);
        host.AddHandler(handler);
        host.SetTask(handler.JobType, _nightly);
        await host.EnqueueAsync(host.AddItem(), handler.JobType, scan: Guid.NewGuid());
        handler.Handle = async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return PostProcessingJobOutcome.Completed;
        };

        // 05:59:59, and the claim takes until 06:00:01.
        host.Clock.Advance(TimeSpan.FromHours(18) - TimeSpan.FromSeconds(1));
        host.OnClaim = () => host.Clock.Advance(TimeSpan.FromSeconds(2));
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        try
        {
            await host.Worker.StartReadyJobsAsync(stopping.Token);
            host.OnClaim = null;
            host.Clock.Advance(TimeSpan.FromHours(1));
            await host.Worker.WaitForRunningJobsAsync().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
        finally
        {
            // A job without a limit only stops with the server.
            await stopping.CancelAsync();
        }

        Assert.Empty(handler.Jobs);
        var stored = Assert.Single(host.GetStored());
        Assert.Equal((PostProcessingJobState.Pending, 0), (stored.State, stored.Attempts));

        // The next night.
        handler.Handle = (_, _) => Task.FromResult(PostProcessingJobOutcome.Completed);
        host.Clock.Advance(TimeSpan.FromHours(20));
        await host.RunAsync();
        Assert.Single(handler.Jobs);
        Assert.Empty(host.GetStored());
    }

    [Fact]
    public async Task TaskWithoutTriggers_OnlyRunsWhatSomebodyAsksFor()
    {
        await using var host = new QueueHost();
        var handler = new FakeHandler(PostProcessingJobTypes.Keyframes);
        host.AddHandler(handler);
        host.SetTask(handler.JobType);

        await host.EnqueueAsync(host.AddItem(), handler.JobType, scan: Guid.NewGuid());
        Assert.Empty(host.GetStored());

        await host.EnqueueAsync(host.AddItem(), handler.JobType, ignoresSchedule: true);
        await host.RunAsync();
        Assert.Single(handler.Jobs);
    }

    [Fact]
    public async Task TaskWithoutTriggers_ReplacesWhatSomebodyAskedForOnceItIsStarted()
    {
        await using var host = new QueueHost();
        var handler = new FakeHandler(PostProcessingJobTypes.Trickplay);
        host.AddHandler(handler);
        host.SetTask(handler.JobType);
        var item = host.AddItem();

        await host.EnqueueAsync(item, handler.JobType, scan: Guid.NewGuid(), replaceExisting: true);
        await host.RunAsync();
        Assert.Empty(handler.Jobs);

        // What the task does.
        await host.EnqueueAsync(item, handler.JobType, ignoresSchedule: true);
        await host.RunAsync();
        Assert.True(Assert.Single(handler.Jobs).ReplaceExisting);
        Assert.Empty(host.GetStored());
    }

    [Fact]
    public async Task JobOfDeletedItem_IsDeletedAndNotAcceptedAgain()
    {
        await using var host = new QueueHost();
        var item = host.AddItem();
        var other = host.AddItem();
        await host.EnqueueAsync(item);
        await using (var context = host.CreateDbContext())
        {
            await context.BaseItems.Where(i => i.Id.Equals(item)).ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        }

        Assert.Empty(host.GetStored());

        await host.Queue.EnqueueAsync(
            [new PostProcessingJob { ItemId = item, JobType = QueueHost.AnyType }, new PostProcessingJob { ItemId = other, JobType = QueueHost.AnyType }],
            TestContext.Current.CancellationToken);
        Assert.Equal(other, Assert.Single(host.GetStored()).ItemId);
    }

    [Fact]
    public async Task JobsWithoutHandler_AreRemoved()
    {
        await using var host = new QueueHost();
        await host.EnqueueAsync(host.AddItem(), "OfRemovedPlugin");
        await host.EnqueueAsync(host.AddItem());

        await host.RunAsync();

        Assert.Single(host.Handlers[0].Jobs);
        Assert.Empty(host.GetStored());
    }

    [Fact]
    public async Task HandlerOfPlugin_ReplacesTheOneBefore()
    {
        await using var host = new QueueHost();
        host.AddHandler(new FakeHandler(QueueHost.AnyType));
        await host.EnqueueAsync(host.AddItem());

        await host.RunAsync();

        Assert.Equal([0, 1], host.Handlers.Select(h => h.Jobs.Count));
    }

    [Fact]
    public async Task Progress_CountsUntilNothingIsLeft()
    {
        await using var host = new QueueHost();
        var reported = new ConcurrentQueue<PostProcessingProgress>();
        host.Queue.ProgressChanged += (_, e) => reported.Enqueue(e.Progress);
        host.Handlers[0].Handle = (job, _) =>
        {
            // More than the time between two reports.
            host.Clock.Advance(TimeSpan.FromSeconds(2));
            return Task.FromResult(job.Priority == 0 ? PostProcessingJobOutcome.Failed : PostProcessingJobOutcome.Completed);
        };
        for (var i = 0; i < 4; i++)
        {
            await host.EnqueueAsync(host.AddItem(), priority: i);
        }

        await host.RunAsync();

        var last = reported.Last();
        Assert.Equal((0, 0, 4, 1), (last.Ready, last.Running, last.Finished, last.Failed));
        Assert.Equal(100, last.Percent);
        Assert.Equal(last, host.Queue.Progress);
        Assert.Equal(reported.Select(p => p.Percent).Order(), reported.Select(p => p.Percent));
        Assert.Contains(reported, p => p.Ready > 0 && p.Percent < 100);

        // Starts from the beginning.
        await host.EnqueueAsync(host.AddItem(), priority: 1);
        await host.RunAsync();
        Assert.Equal((1, 0), (host.Queue.Progress.Finished, host.Queue.Progress.Failed));
    }

    [Theory]
    [InlineData(2, new[] { 3, 2, 1, 0 })]
    [InlineData(0, new[] { 3, 0 })]
    public async Task Progress_IsReportedWhileJobsStart(int secondsBetweenJobs, int[] ready)
    {
        await using var host = new QueueHost();
        AllowAtOnce(host, 8);
        for (var i = 0; i < 4; i++)
        {
            await host.EnqueueAsync(host.AddItem());
        }

        var reported = new ConcurrentQueue<int>();
        host.Queue.ProgressChanged += (_, e) => reported.Enqueue(e.Progress.Ready);
        host.OnClaim = () => host.Clock.Advance(TimeSpan.FromSeconds(secondsBetweenJobs));

        await host.RunAsync();

        // How many are running or finished depends on how fast they are.
        Assert.Equal(ready, reported.Distinct());
    }

    [Fact]
    public async Task Service_WaitsForTheServerAndPutsBackWhatRunsWhenItStops()
    {
        await using var host = new QueueHost();
        host.ApplicationHost.Setup(h => h.CoreStartupHasCompleted).Returns(false);
        host.Handlers[0].Handle = async (_, cancellationToken) =>
        {
            // As most of the managers do: being stopped looks like a failure.
            await Task.Delay(Timeout.Infinite, cancellationToken).ContinueWith(_ => { }, TaskScheduler.Default);
            return PostProcessingJobOutcome.Retry;
        };
        await host.EnqueueAsync(host.AddItem());

        await host.Worker.StartAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(() =>
        {
            host.Clock.Advance(TimeSpan.FromSeconds(1));
            return host.ApplicationHost.Invocations.Count > 2;
        });
        Assert.Empty(host.Handlers[0].Jobs);

        host.ApplicationHost.Setup(h => h.CoreStartupHasCompleted).Returns(true);
        await WaitUntilAsync(() =>
        {
            host.Clock.Advance(TimeSpan.FromSeconds(1));
            return host.Handlers[0].Jobs.Count == 1;
        });

        await host.Worker.StopAsync(TestContext.Current.CancellationToken);
        var job = Assert.Single(host.GetStored());
        Assert.Equal((PostProcessingJobState.Pending, 0), (job.State, job.Attempts));
    }

    [Fact]
    public async Task Service_StartsNewJobsRightAway()
    {
        await using var host = new QueueHost();
        await host.Worker.StartAsync(TestContext.Current.CancellationToken);

        // The clock stands still, so only the queue and finished jobs can wake the worker.
        for (var i = 1; i <= 3; i++)
        {
            await host.EnqueueAsync(host.AddItem());
            await host.EnqueueAsync(host.AddItem());

            // Once it has reported that nothing is left, it does not look again by itself.
            var started = i * 2;
            await WaitUntilAsync(() => host.Handlers[0].Jobs.Count == started && host.GetStored().Count == 0 && host.Queue.Progress is { Ready: 0, Running: 0 });
        }

        await host.Worker.StopAsync(TestContext.Current.CancellationToken);
        Assert.Empty(host.GetStored());
    }

    private static async Task WaitAsync(SemaphoreSlim semaphore, int count)
    {
        for (var i = 0; i < count; i++)
        {
            Assert.True(await semaphore.WaitAsync(_timeout, TestContext.Current.CancellationToken));
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(_timeout);
        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    private static void AllowAtOnce(QueueHost host, int limit)
    {
        host.Options.PostProcessingMaxDegreeOfParallelism = limit;
        host.Options.PostProcessingJobLimits = [new() { JobType = QueueHost.AnyType, MaxDegreeOfParallelism = limit }];
    }
}
