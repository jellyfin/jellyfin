using System.Collections.Generic;
using System.ComponentModel;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Api.Models.ScannerDtos;

/// <summary>
/// The progress of all scans.
/// </summary>
public class LibraryRefreshProgressDto
{
    /// <summary>
    /// Gets or sets whether a scan is running or waiting.
    /// </summary>
    [DefaultValue(ScanState.Unknown)]
    public required ScanState State { get; set; }

    /// <summary>
    /// Gets or sets the scans, with the running ones first, followed by the queued ones in the order in which they start.
    /// </summary>
    public required IReadOnlyList<ScanProgressDto> Scans { get; set; }

    /// <summary>
    /// Gets or sets the progress of post-processing, which goes on after the scans.
    /// </summary>
    // PostProcessingProgress is an internal model that is returned directly instead of a DTO, so changing it changes the API.
    public required PostProcessingProgress PostProcessing { get; set; }
}
