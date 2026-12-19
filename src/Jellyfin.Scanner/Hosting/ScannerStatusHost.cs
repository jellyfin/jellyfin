using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Configuration;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Hosting;

/// <summary>
/// Logs at startup which scanner is active. While the rewrite is incomplete, enabling the new scanner has no effect
/// and this host says so.
/// </summary>
internal sealed class ScannerStatusHost : IHostedService
{
    private readonly IConfigurationManager _configurationManager;
    private readonly ILogger<ScannerStatusHost> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ScannerStatusHost"/> class.
    /// </summary>
    /// <param name="configurationManager">The configuration manager.</param>
    /// <param name="logger">The logger.</param>
    public ScannerStatusHost(IConfigurationManager configurationManager, ILogger<ScannerStatusHost> logger)
    {
        _configurationManager = configurationManager;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_configurationManager.GetScannerOptions().UseNewScanner)
        {
            _logger.LogWarning("UseNewScanner is enabled, but the new scanner is not complete yet. It scans what the library monitor reports. Library scans and refreshes keep using the legacy scanner");
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
