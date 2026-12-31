using System.Collections.Generic;

namespace Jellyfin.Api.Models.ScannerDtos;

/// <summary>
/// Everything that is excluded from library scans.
/// </summary>
public class ScanExclusionsDto
{
    /// <summary>
    /// Gets or sets the rules that apply to every library.
    /// </summary>
    public required IReadOnlyList<ScanIgnoreRuleDto> Rules { get; set; }

    /// <summary>
    /// Gets or sets the libraries with the exclusions configured for them.
    /// </summary>
    public required IReadOnlyList<LibraryScanExclusionsDto> Libraries { get; set; }
}
