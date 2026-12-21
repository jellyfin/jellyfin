using System;
using System.Collections.Generic;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Api.Models.ScannerDtos;

/// <summary>
/// The scan exclusions configured for one library.
/// </summary>
public class LibraryScanExclusionsDto
{
    /// <summary>
    /// Gets or sets the library ID.
    /// </summary>
    public required Guid LibraryId { get; set; }

    /// <summary>
    /// Gets or sets the library name.
    /// </summary>
    public required string LibraryName { get; set; }

    /// <summary>
    /// Gets or sets the exclusions that apply to the folders of the library. <c>.ignore</c> files further down in
    /// a library are not listed.
    /// </summary>
    public required IReadOnlyList<LibraryScanExclusion> Exclusions { get; set; }
}
