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
/// results for the duration of the scan through <see cref="ScanContext.Scope"/>. It must not access
/// the database and must not start its own parallel work. It must be thread safe.
/// </para>
/// </remarks>
public interface IScanIgnoreRule
{
    /// <summary>
    /// Checks whether a file or folder is excluded from the scan.
    /// </summary>
    /// <param name="fileInfo">The file or folder.</param>
    /// <param name="context">The scan context.</param>
    /// <returns><c>true</c> to exclude the path.</returns>
    bool ShouldIgnore(FileSystemMetadata fileInfo, ScanContext context);
}
