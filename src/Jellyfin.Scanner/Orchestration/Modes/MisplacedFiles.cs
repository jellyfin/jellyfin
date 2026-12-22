using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Aggregation.Stored;
using Jellyfin.Scanner.Orchestration.Pipeline;
using Jellyfin.Scanner.Persistence;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.Orchestration.Modes;

/// <summary>
/// Finds unchanged files whose item belongs somewhere else now, because a file next to them came or went. The only file of an
/// audiobook, for example, is the book itself, but once there is a second one, the folder is the book. What belonged to a deleted
/// file, such as its trailer or its second part, belongs to another file from now on, or is a video of its own.
/// </summary>
internal sealed class MisplacedFiles
{
    private readonly FileWalker _walker;
    private readonly LibraryStructures _structures;
    private readonly IFileSystem _fileSystem;

    /// <summary>
    /// Initializes a new instance of the <see cref="MisplacedFiles"/> class.
    /// </summary>
    /// <param name="walker">Stage 1.</param>
    /// <param name="structures">The structure of the libraries.</param>
    /// <param name="fileSystem">The file system.</param>
    public MisplacedFiles(FileWalker walker, LibraryStructures structures, IFileSystem fileSystem)
    {
        _walker = walker;
        _structures = structures;
        _fileSystem = fileSystem;
    }

    /// <summary>
    /// Gets the files that are in the same folder as a deleted one, and the extras and parts of its item.
    /// </summary>
    /// <param name="removedFiles">The deleted files.</param>
    /// <param name="root">The library root.</param>
    /// <param name="run">The scan.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The files that have an item.</returns>
    public async Task<IReadOnlyList<ScannedFile>> GetNeighboursAsync(
        IEnumerable<ScannedFile> removedFiles,
        LibraryScanRoot root,
        ScanRun run,
        CancellationToken cancellationToken)
    {
        var structure = _structures.Get(run.CreateContext(root));
        var removed = removedFiles.ToList();
        var owned = removed
            .SelectMany(f => structure.GetOwnedFiles(f.KnownItemId!.Value))
            .DistinctBy(i => i.Path, IdentityKey.PathComparer)
            .ToDictionary(i => i.Path!, IdentityKey.PathComparer);
        var folders = removed.Select(f => f.Path).Concat(owned.Keys).Select(p => Path.GetDirectoryName(p)!).Distinct(StringComparer.Ordinal);
        var neighbours = new List<ScannedFile>();
        foreach (var folder in folders.Where(_fileSystem.DirectoryExists))
        {
            var context = run.CreateContext(root with { StartPath = folder, IsRecursive = false });
            await foreach (var file in _walker.WalkAsync(context, cancellationToken).ConfigureAwait(false))
            {
                if ((structure.FindFile(file.Path) ?? owned.GetValueOrDefault(file.Path)) is { } item)
                {
                    neighbours.Add(file with { ChangeKind = FileChangeKind.Unchanged, KnownItemId = item.ItemId });
                }
            }
        }

        return neighbours;
    }

    /// <summary>
    /// Checks whether the item of a file is in another folder than it would be if the file was new, or belongs to one that is gone.
    /// </summary>
    /// <param name="result">What the file is.</param>
    /// <param name="removedFiles">The files that are gone.</param>
    /// <param name="context">The scan context.</param>
    /// <returns><c>true</c> if the item has to be updated.</returns>
    public bool IsMisplaced(IdentificationResult result, RemovedFiles removedFiles, ScanContext context)
    {
        ArgumentNullException.ThrowIfNull(result);

        var candidate = result.Candidates[0];
        var structure = _structures.Get(context);
        if (result.File.KnownItemId is not { } id || structure.Find(id) is not { } item)
        {
            return false;
        }

        // An extra has an owner, not a folder.
        if (!item.OwnerId.Equals(Guid.Empty) || candidate.Kind == MediaKind.Extra)
        {
            return removedFiles.Contains(item.OwnerId);
        }

        var foundPath = candidate.Containers.LastOrDefault(c => !string.IsNullOrEmpty(c.Path))?.Path;
        return IdentityKey.FromOptionalPath(structure.GetParent(item)?.Path) != IdentityKey.FromOptionalPath(foundPath);
    }
}
