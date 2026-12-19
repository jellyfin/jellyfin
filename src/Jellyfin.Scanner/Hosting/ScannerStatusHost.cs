using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Configuration;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Hosting;

/// <summary>
/// Logs at startup if the new scanner is active. It is still experimental, so whoever reads the log of a problem should know.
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
            _logger.LogWarning("Libraries are scanned by the new scanner, which is experimental. Set UseNewScanner to false in scanner.xml to go back to the legacy scanner");
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
