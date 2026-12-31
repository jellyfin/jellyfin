using System.Collections.Generic;

namespace Jellyfin.Api.Models.ScannerDtos;

/// <summary>
/// An exclusion that a user configured for one library, for example with an <c>.ignore</c> file.
/// </summary>
public class LibraryScanExclusionDto
{
    /// <summary>
    /// Gets or sets the path of the file that configures the exclusion.
    /// </summary>
    public required string SourcePath { get; set; }

    /// <summary>
    /// Gets or sets the configured patterns.
    /// </summary>
    public required IReadOnlyList<string> Patterns { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether everything is excluded, regardless of <see cref="Patterns"/>.
    /// </summary>
    public required bool ExcludesEverything { get; set; }
}
