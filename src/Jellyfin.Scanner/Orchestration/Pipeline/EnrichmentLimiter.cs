using System.Collections.Concurrent;
using System.Threading;
using Jellyfin.Scanner.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;

namespace Jellyfin.Scanner.Orchestration.Pipeline;

/// <summary>
/// Keeps Stage 3 within <see cref="ScannerOptions.EnrichmentMaxDegreeOfParallelism"/>. All scans share the limit.
/// </summary>
internal sealed class EnrichmentLimiter
{
    // Scans that started before the setting was changed keep the limit they started with.
    private readonly ConcurrentDictionary<int, SemaphoreSlim> _slots = new();
    private readonly IServerConfigurationManager _configurationManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="EnrichmentLimiter"/> class.
    /// </summary>
    /// <param name="configurationManager">The configuration manager.</param>
    public EnrichmentLimiter(IServerConfigurationManager configurationManager)
    {
        _configurationManager = configurationManager;
    }

    /// <summary>
    /// Creates the limit for a scan that starts now.
    /// </summary>
    /// <returns>The limit.</returns>
    public EnrichmentLimit Create()
    {
        var max = _configurationManager.GetScannerOptions().GetMaxDegreeOfParallelism(ScanStage.Enrichment);
        return new EnrichmentLimit(_slots.GetOrAdd(max, m => new SemaphoreSlim(m, m)), max);
    }
}
