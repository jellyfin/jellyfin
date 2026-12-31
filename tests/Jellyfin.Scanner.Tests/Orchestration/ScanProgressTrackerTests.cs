using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Scanner.Orchestration.Progress;
using Jellyfin.Scanner.Tests.PostProcessing;
using MediaBrowser.Controller.Scanning.Model;
using Xunit;

namespace Jellyfin.Scanner.Tests.Orchestration;

public class ScanProgressTrackerTests
{
    private readonly Guid _id = Guid.NewGuid();
    private readonly ManualClock _clock = new(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
    private readonly List<ScanProgress> _reports = [];

    [Fact]
    public void Counts_AreKeptPerStage()
    {
        var tracker = Create();
        tracker.AddFile();
        tracker.AddFile();
        Assert.Equal(ScanStage.FileScan, tracker.Current.Stage);
        tracker.AddIdentified();
        tracker.AddSearchedLibrary(3);
        tracker.AddEnriched();
        tracker.AddPersisted(3, 2, 7);
        tracker.AddFile();

        Assert.Equal(
            new ScanProgress
            {
                CorrelationId = _id,
                Stage = ScanStage.Persistence,
                FilesFound = 3,
                Identified = 1,
                Enriched = 1,
                Persisted = 2,
                QueuedForPostProcessing = 7,
                Percent = tracker.Current.Percent
            },
            tracker.Current);
    }

    [Fact]
    public void Percent_OnlyGoesUpAndEndsAt100()
    {
        var tracker = Create();
        tracker.SetLibraries(2);
        for (var library = 0; library < 2; library++)
        {
            Step(tracker.AddFile);
            Step(() => tracker.AddSearchedLibrary(10));
            for (var i = 0; i < 10; i++)
            {
                Step(tracker.AddEnriched);
            }

            Step(() => tracker.AddPersisted(10, 10, 0));
            Assert.Equal(47.5 * (library + 1), tracker.Current.Percent, 5);
        }

        Step(() => tracker.SetEndProgress(50));
        Assert.Equal(97.5, tracker.Current.Percent, 5);
        Step(() => tracker.SetEndProgress(20));
        Step(() => tracker.SetEndProgress(100));

        var percents = _reports.Select(r => r.Percent).ToList();
        Assert.Equal(percents.Order(), percents);
        Assert.Equal((0, 100), (percents[0], percents[^1]));

        // Most steps of the items can be seen.
        Assert.True(percents.Distinct().Count() > 20);
    }

    [Fact]
    public void NothingToDo_IsDone()
    {
        var tracker = Create();
        tracker.AddSearchedLibrary(0);
        Assert.Equal(95, tracker.Current.Percent, 5);
    }

    [Fact]
    public void Reports_AreLimited_ButNotTheLastOne()
    {
        var tracker = Create();
        for (var i = 0; i < 1000; i++)
        {
            tracker.AddFile();
        }

        Assert.Equal(1, Assert.Single(_reports).FilesFound);
        _clock.Advance(TimeSpan.FromMilliseconds(249));
        tracker.AddFile();
        Assert.Single(_reports);
        _clock.Advance(TimeSpan.FromMilliseconds(1));
        tracker.AddFile();
        Assert.Equal([1, 1002], _reports.Select(r => r.FilesFound));

        tracker.SetEndProgress(50);
        Assert.Equal(2, _reports.Count);
        tracker.SetEndProgress(100);
        Assert.Equal(100, _reports[2].Percent);
    }

    private ScanProgressTracker Create() => new(_id, _reports.Add, _clock);

    private void Step(Action action)
    {
        _clock.Advance(TimeSpan.FromSeconds(1));
        action();
    }
}
