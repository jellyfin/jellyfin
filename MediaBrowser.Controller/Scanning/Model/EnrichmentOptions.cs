using System;
using MediaBrowser.Model.Configuration;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// Settings handed to every <see cref="IMetadataEnricher"/>.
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
    /// Gets a value indicating whether media files may be probed (ffprobe). Enrichers only
    /// probe new and changed files, or all of them when a full refresh is requested.
    /// </summary>
    public bool AllowMediaProbe { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether something that is not a local file may be probed too. That takes long, so it is only
    /// done when somebody plays it.
    /// </summary>
    public bool AllowRemoteProbe { get; init; }

    /// <summary>
    /// Gets the correlation ID of the scan.
    /// </summary>
    public Guid CorrelationId { get; init; }
}
