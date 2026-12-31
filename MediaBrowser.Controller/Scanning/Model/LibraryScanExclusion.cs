using System.Collections.Generic;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// An exclusion that a user configured for one library, for example with an <c>.ignore</c> file.
/// </summary>
public sealed record LibraryScanExclusion
{
    /// <summary>
    /// Gets the path of the file that configures the exclusion.
    /// </summary>
    public required string SourcePath { get; init; }

    /// <summary>
    /// Gets the configured patterns.
    /// </summary>
    public IReadOnlyList<string> Patterns { get; init; } = [];

    /// <summary>
    /// Gets a value indicating whether everything is excluded, regardless of <see cref="Patterns"/>.
    /// </summary>
    public bool ExcludesEverything { get; init; }
}
