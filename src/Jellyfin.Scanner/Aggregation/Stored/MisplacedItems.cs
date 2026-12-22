using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Aggregation.Stored;

/// <summary>
/// Finds out which stored items belong somewhere else now, because a file next to them came or went. The only file of an
/// audiobook, for example, is the book itself, but once there is a second one, the folder is the book. What belonged to a deleted
/// file, such as its trailer or its second part, belongs to another file from now on, or is a video of its own.
/// </summary>
internal sealed class MisplacedItems
{
    private readonly LibraryStructures _structures;

    /// <summary>
    /// Initializes a new instance of the <see cref="MisplacedItems"/> class.
    /// </summary>
    /// <param name="structures">The structure of the libraries.</param>
    public MisplacedItems(LibraryStructures structures)
    {
        _structures = structures;
    }

    /// <summary>
    /// Gets where the files are that deleted ones can affect: next to them, and next to the extras and parts of their items.
    /// </summary>
    /// <param name="removedFiles">The deleted files.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The folders, and a function that gets the item of a file in them, or <c>null</c> if it has none.</returns>
    public (IReadOnlyList<string> Folders, Func<string, KnownItem?> FindItem) GetAffected(IReadOnlyCollection<ScannedFile> removedFiles, ScanContext context)
    {
        // They do not have to be in a folder that is scanned.
        var structure = _structures.Get(context);
        var removedIds = removedFiles.Select(f => f.KnownItemId!.Value).ToList();
        structure.LoadOwnedFiles(removedIds);
        var owned = removedIds
            .SelectMany(structure.GetOwnedFiles)
            .DistinctBy(i => i.Path, IdentityKey.PathComparer)
            .ToDictionary(i => i.Path!, IdentityKey.PathComparer);
        var folders = removedFiles.Select(f => f.Path).Concat(owned.Keys).Select(p => Path.GetDirectoryName(p)!).Distinct(StringComparer.Ordinal).ToList();
        folders.ForEach(f => structure.LoadFiles(new FolderScope(f, false)));
        return (folders, path => structure.FindFile(path) ?? owned.GetValueOrDefault(path));
    }

    /// <summary>
    /// Checks whether the item of a file is in another folder than it would be if the file was new, or belongs to one that is gone.
    /// </summary>
    /// <param name="result">What the file is.</param>
    /// <param name="isRemoved">Tells whether the file of an item is gone.</param>
    /// <param name="context">The scan context.</param>
    /// <returns><c>true</c> if the item has to be updated.</returns>
    public bool IsMisplaced(IdentificationResult result, Func<Guid, bool> isRemoved, ScanContext context)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(isRemoved);

        var candidate = result.Candidates[0];
        var structure = _structures.Get(context);
        if (result.File.KnownItemId is not { } id || structure.Find(id) is not { } item)
        {
            return false;
        }

        // An extra has an owner, not a folder.
        if (!item.OwnerId.Equals(Guid.Empty) || candidate.Kind == MediaKind.Extra)
        {
            return isRemoved(item.OwnerId);
        }

        var foundPath = candidate.Containers.LastOrDefault(c => !string.IsNullOrEmpty(c.Path))?.Path;
        return IdentityKey.FromOptionalPath(structure.GetParent(item)?.Path) != IdentityKey.FromOptionalPath(foundPath);
    }
}
