using System.Collections.Generic;

namespace Jellyfin.Api.Models.ScannerDtos;

/// <summary>
/// A rule that excludes files and folders from library scans.
/// </summary>
public class ScanIgnoreRuleDto
{
    /// <summary>
    /// Gets or sets the name of the rule.
    /// </summary>
    public required string Name { get; set; }

    /// <summary>
    /// Gets or sets the patterns the rule applies to every library. Empty if the rule is not based on patterns.
    /// </summary>
    public required IReadOnlyList<string> Patterns { get; set; }
}
