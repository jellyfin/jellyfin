using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Model.Configuration;

namespace Jellyfin.Scanner.Enrichment;

/// <summary>
/// Keeps the scanner within <see cref="ScannerOptions.MetadataProviderLimits"/>. All scans share the limits.
/// </summary>
internal sealed class ProviderThrottle
{
    private readonly ConcurrentDictionary<(string Name, int MaxCalls), Gate> _gates = new();
    private readonly IServerConfigurationManager _configurationManager;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="ProviderThrottle"/> class.
    /// </summary>
    /// <param name="configurationManager">The configuration manager.</param>
    /// <param name="timeProvider">The clock.</param>
    public ProviderThrottle(IServerConfigurationManager configurationManager, TimeProvider timeProvider)
    {
        _configurationManager = configurationManager;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Checks whether there is a limit for a provider.
    /// </summary>
    /// <param name="providerName">The name of the provider.</param>
    /// <returns><c>true</c> if there is.</returns>
    public bool IsLimited(string providerName) => FindLimit(providerName) is not null;

    /// <summary>
    /// Calls a provider as soon as its limit allows it.
    /// </summary>
    /// <typeparam name="T">The type of the result.</typeparam>
    /// <param name="providerName">The name of the provider.</param>
    /// <param name="call">The call.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The result of the call.</returns>
    public async Task<T> RunAsync<T>(string providerName, Func<Task<T>> call, CancellationToken cancellationToken)
    {
        if (FindLimit(providerName) is not { } limit)
        {
            return await call().ConfigureAwait(false);
        }

        var maxCalls = limit.MaxDegreeOfParallelism > 0 ? limit.MaxDegreeOfParallelism : int.MaxValue;
        var gate = _gates.GetOrAdd((providerName.ToUpperInvariant(), maxCalls), key => new Gate(key.MaxCalls));
        await gate.Calls.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var delay = gate.ReserveStart(_timeProvider.GetUtcNow(), TimeSpan.FromMilliseconds(Math.Max(0, limit.MinimumIntervalMilliseconds)));
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, _timeProvider, cancellationToken).ConfigureAwait(false);
            }

            return await call().ConfigureAwait(false);
        }
        finally
        {
            gate.Calls.Release();
        }
    }

    private MetadataProviderLimit? FindLimit(string providerName)
        => Array.Find(
            _configurationManager.GetScannerOptions().MetadataProviderLimits ?? [],
            l => string.Equals(l.ProviderName, providerName, StringComparison.OrdinalIgnoreCase));

    private sealed class Gate(int maxCalls)
    {
        private long _nextStartTicks;

        public SemaphoreSlim Calls { get; } = new(maxCalls, maxCalls);

        public TimeSpan ReserveStart(DateTimeOffset now, TimeSpan interval)
        {
            while (true)
            {
                var nextTicks = Interlocked.Read(ref _nextStartTicks);
                var startTicks = Math.Max(nextTicks, now.UtcTicks);
                if (Interlocked.CompareExchange(ref _nextStartTicks, startTicks + interval.Ticks, nextTicks) == nextTicks)
                {
                    return TimeSpan.FromTicks(startTicks - now.UtcTicks);
                }
            }
        }
    }
}
