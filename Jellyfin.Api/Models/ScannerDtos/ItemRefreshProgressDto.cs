using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace Jellyfin.Api.Models.ScannerDtos;

/// <summary>
/// The progress of the refresh of an item.
/// </summary>
public class ItemRefreshProgressDto
{
    /// <summary>
    /// Gets or sets the ID of the item.
    /// </summary>
    public required Guid ItemId { get; set; }

    /// <summary>
    /// Gets or sets whether the item is being refreshed or waits for it.
    /// </summary>
    [DefaultValue(ScanState.Unknown)]
    public required ScanState State { get; set; }

    /// <summary>
    /// Gets or sets the scans that cover the item, with the running ones first. Besides refreshes of the item itself, these are
    /// scans of something it is in, such as its library.
    /// </summary>
    public required IReadOnlyList<ScanProgressDto> Scans { get; set; }
}
