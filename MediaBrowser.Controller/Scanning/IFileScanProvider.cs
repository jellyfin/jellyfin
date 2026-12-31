using System.Collections.Generic;
using System.Threading;
using MediaBrowser.Controller.Scanning.Model;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// Stage 1: finds candidate media files under a library root.
/// </summary>
/// <remarks>
/// A provider streams what it finds and must not build the whole tree in memory. It decides only what
/// counts as a candidate for it (by extension, by folder structure); the global exclusions are applied by
/// the orchestrator through <see cref="IScanIgnoreRule"/>s, which a provider can evaluate before it
/// descends into a folder.
/// <para>
/// A provider must not access the database, must not identify files (that is Stage 2) and must not start
/// its own parallel work; the orchestrator decides how many roots are walked at once.
/// </para>
/// </remarks>
public interface IFileScanProvider
{
    /// <summary>
    /// Gets the name of the provider, used in logs.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Walks a library root and yields its candidate files with their sidecars attached.
    /// </summary>
    /// <param name="root">The library root.</param>
    /// <param name="context">The scan context.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The candidate files.</returns>
    IAsyncEnumerable<ScannedFile> ScanAsync(LibraryScanRoot root, ScanContext context, CancellationToken cancellationToken);
}
