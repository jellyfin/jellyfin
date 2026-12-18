using System;
using MediaBrowser.Model.Configuration;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// Per-scan settings handed to every <see cref="IMetadataEnricher"/>.
/// </summary>
public sealed record EnrichmentOptions
{
    /// <summary>
    /// Gets the refresh options of the request.
    /// </summary>
    public ScanRefreshOptions RefreshOptions { get; init; } = ScanRefreshOptions.Default;

    /// <summary>
    /// Gets the options of the library the item belongs to.
    /// </summary>
    public required LibraryOptions LibraryOptions { get; init; }

    /// <summary>
    /// Gets a value indicating whether media files may be probed (ffprobe). The orchestrator clears it for unchanged files unless a refresh is forced.
    /// </summary>
    public bool AllowMediaProbe { get; init; } = true;

    /// <summary>
    /// Gets the correlation ID of the scan.
    /// </summary>
    public Guid CorrelationId { get; init; }
}
