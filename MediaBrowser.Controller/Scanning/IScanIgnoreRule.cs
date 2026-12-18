using System.Collections.Generic;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// A global rule that excludes files and folders from every scan.
/// </summary>
/// <remarks>
/// Ignore rules are owned and applied by the orchestrator before a path reaches any
/// <see cref="IFileScanProvider"/>; providers do not apply them again. A rule that returns <c>true</c>
/// for a folder excludes the whole subtree, so the scanner never descends into it.
/// <para>
/// A rule may read the file system (for example to look for an <c>.ignore</c> file) and may cache
/// results for as long as the <see cref="ScanContext"/> lives. It must not access the database and must
/// not start its own parallel work. It must be thread safe. If a rule cannot decide because of an I/O
/// error it must throw: the scanner then leaves the folder as it is in the library.
/// </para>
/// </remarks>
public interface IScanIgnoreRule
{
    /// <summary>
    /// Gets the name of the rule, shown to administrators and used in logs.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Gets the patterns this rule applies to every library, for display. Empty if the rule is not based on patterns.
    /// </summary>
    IReadOnlyList<string> Patterns => [];

    /// <summary>
    /// Checks whether a file or folder is excluded from the scan.
    /// </summary>
    /// <param name="fileInfo">The file or folder.</param>
    /// <param name="context">The scan context.</param>
    /// <returns><c>true</c> to exclude the path.</returns>
    bool ShouldIgnore(FileSystemMetadata fileInfo, ScanContext context);

    /// <summary>
    /// Gets the exclusions that were configured for one library root, for display.
    /// </summary>
    /// <param name="root">The library root.</param>
    /// <returns>The exclusions, or an empty list if the rule has none for this root.</returns>
    IReadOnlyList<LibraryScanExclusion> GetLibraryExclusions(LibraryScanRoot root) => [];
}
