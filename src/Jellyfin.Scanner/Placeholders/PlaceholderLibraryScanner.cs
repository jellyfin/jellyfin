using System;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Placeholders;

/// <summary>
/// Stand-in for <see cref="ILibraryScanner"/> until the orchestrator (card O4.2) exists. It does no work.
/// </summary>
[ScannerPlaceholder]
internal sealed class PlaceholderLibraryScanner : ILibraryScanner
{
    private readonly ILogger<PlaceholderLibraryScanner> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="PlaceholderLibraryScanner"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    public PlaceholderLibraryScanner(ILogger<PlaceholderLibraryScanner> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public event EventHandler<ScanProgressEventArgs>? ProgressChanged
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    public event EventHandler<ScanCompletedEventArgs>? ScanCompleted
    {
        add { }
        remove { }
    }

    /// <inheritdoc />
    public bool IsScanRunning => false;

    /// <inheritdoc />
    public Task<ScanResult> QueueScan(ScanRequest request) => Task.FromResult(NotAvailable(request));

    /// <inheritdoc />
    public Task<ScanResult> RunAsync(ScanRequest request, IProgress<double>? progress, CancellationToken cancellationToken)
        => Task.FromResult(NotAvailable(request));

    private ScanResult NotAvailable(ScanRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        _logger.LogWarning("Scan request {CorrelationId} ignored: the new scanner has no orchestrator yet", request.CorrelationId);
        return new ScanResult
        {
            Request = request,
            Status = ScanStatus.Failed,
            StartedUtc = DateTime.UtcNow,
            Error = new NotSupportedException("The new scanner is not implemented yet.")
        };
    }
}
