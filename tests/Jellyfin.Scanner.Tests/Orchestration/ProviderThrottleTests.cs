using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Enrichment;
using Jellyfin.Scanner.Tests.PostProcessing;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Model.Configuration;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Orchestration;

public class ProviderThrottleTests
{
    private readonly ManualClock _clock = new(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
    private readonly ScannerOptions _options = new();
    private readonly ProviderThrottle _throttle;

    public ProviderThrottleTests()
    {
        _throttle = new ProviderThrottle(Mock.Of<IServerConfigurationManager>(c => c.GetConfiguration("scanner") == _options), _clock);
    }

    [Fact]
    public async Task CallsAtOnce_AreLimitedPerProvider()
    {
        _options.MetadataProviderLimits = [new MetadataProviderLimit { ProviderName = "Slow", MaxDegreeOfParallelism = 2 }];
        Assert.True(_throttle.IsLimited("slow"));
        Assert.False(_throttle.IsLimited("Fast"));

        var release = new TaskCompletionSource<int>();
        var running = 0;
        var slow = Enumerable.Range(0, 5).Select(_ => RunAsync("Slow")).ToList();
        Assert.Equal(2, running);
        var fast = Enumerable.Range(0, 5).Select(_ => RunAsync("Fast")).ToList();
        Assert.Equal(7, running);

        release.SetResult(1);
        await Task.WhenAll(slow.Concat(fast)).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(10, running);

        Task<int> RunAsync(string name) => _throttle.RunAsync(
            name,
            () =>
            {
                Interlocked.Increment(ref running);
                return release.Task;
            },
            CancellationToken.None);
    }

    [Fact]
    public async Task Interval_SpreadsCalls()
    {
        _options.MetadataProviderLimits = [new MetadataProviderLimit { ProviderName = "Slow", MinimumIntervalMilliseconds = 500 }];
        var started = new List<int>();
        var calls = Enumerable.Range(0, 3).Select(i => _throttle.RunAsync(
            "Slow",
            () =>
            {
                started.Add(i);
                return Task.FromResult(i);
            },
            CancellationToken.None)).ToList();

        Assert.Equal([0], started);
        _clock.Advance(TimeSpan.FromMilliseconds(499));
        Assert.Equal([0], started);
        _clock.Advance(TimeSpan.FromMilliseconds(1));
        await calls[1].WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal([0, 1], started);
        _clock.Advance(TimeSpan.FromMilliseconds(500));
        var results = await Task.WhenAll(calls);
        Assert.Equal([0, 1, 2], results);
    }

    [Fact]
    public async Task FailedCall_FreesItsPlace()
    {
        _options.MetadataProviderLimits = [new MetadataProviderLimit { ProviderName = "Slow", MaxDegreeOfParallelism = 1 }];
        await Assert.ThrowsAsync<InvalidOperationException>(() => _throttle.RunAsync<int>("Slow", () => throw new InvalidOperationException(), CancellationToken.None));
        Assert.Equal(1, await _throttle.RunAsync("Slow", () => Task.FromResult(1), CancellationToken.None));
    }
}
