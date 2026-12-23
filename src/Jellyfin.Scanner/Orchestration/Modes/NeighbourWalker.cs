using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Aggregation.Stored;
using Jellyfin.Scanner.Orchestration.Pipeline;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.Orchestration.Modes;

/// <summary>
/// Runs Stage 1 again for the folders of files that deleted ones can affect.
/// </summary>
internal sealed class NeighbourWalker
{
    private readonly FileWalker _walker;
    private readonly MisplacedItems _misplacedItems;
    private readonly IFileSystem _fileSystem;

    /// <summary>
    /// Initializes a new instance of the <see cref="NeighbourWalker"/> class.
    /// </summary>
    /// <param name="walker">Stage 1.</param>
    /// <param name="misplacedItems">Knows what a deleted file can affect.</param>
    /// <param name="fileSystem">The file system.</param>
    public NeighbourWalker(FileWalker walker, MisplacedItems misplacedItems, IFileSystem fileSystem)
    {
        _walker = walker;
        _misplacedItems = misplacedItems;
        _fileSystem = fileSystem;
    }

    /// <summary>
    /// Gets the files that deleted ones can affect.
    /// </summary>
    /// <param name="removedFiles">The deleted files.</param>
    /// <param name="root">The library root.</param>
    /// <param name="run">The scan.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The files that have an item.</returns>
    public async Task<IReadOnlyList<ScannedFile>> WalkAsync(IEnumerable<ScannedFile> removedFiles, LibraryScanRoot root, ScanRun run, CancellationToken cancellationToken)
    {
        var (folders, findItem) = _misplacedItems.GetAffected(removedFiles.ToList(), run.CreateContext(root));
        return await WalkAsync(folders, findItem, root, run, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Gets files that have an item, wherever the scan looks for changes.
    /// </summary>
    /// <param name="paths">The paths of the files.</param>
    /// <param name="root">The library root.</param>
    /// <param name="run">The scan.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Those that are still there.</returns>
    public async Task<IReadOnlyList<ScannedFile>> WalkAsync(IEnumerable<string> paths, LibraryScanRoot root, ScanRun run, CancellationToken cancellationToken)
    {
        var wanted = paths.ToHashSet(IdentityKey.PathComparer);
        var findItem = _misplacedItems.GetFinder(run.CreateContext(root));
        var folders = wanted.Select(p => Path.GetDirectoryName(p)!).Distinct(IdentityKey.PathComparer);
        return await WalkAsync(folders, p => wanted.Contains(p) ? findItem(p) : null, root, run, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<ScannedFile>> WalkAsync(
        IEnumerable<string> folders,
        Func<string, KnownItem?> findItem,
        LibraryScanRoot root,
        ScanRun run,
        CancellationToken cancellationToken)
    {
        var neighbours = new List<ScannedFile>();
        foreach (var folder in folders.Where(_fileSystem.DirectoryExists))
        {
            var context = run.CreateContext(root with { StartPath = folder, IsRecursive = false });
            await foreach (var file in _walker.WalkAsync(context, cancellationToken).ConfigureAwait(false))
            {
                if (findItem(file.Path) is { } item)
                {
                    neighbours.Add(file with { ChangeKind = FileChangeKind.Unchanged, KnownItemId = item.ItemId });
                }
            }
        }

        return neighbours;
    }
}
