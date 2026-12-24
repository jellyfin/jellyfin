using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Scanner.Aggregation.Containers;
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
    private readonly CarrierFactory _carriers;

    /// <summary>
    /// Initializes a new instance of the <see cref="MisplacedItems"/> class.
    /// </summary>
    /// <param name="structures">The structure of the libraries.</param>
    /// <param name="carriers">Knows what the folder of a file is about.</param>
    public MisplacedItems(LibraryStructures structures, CarrierFactory carriers)
    {
        _structures = structures;
        _carriers = carriers;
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
    /// Gets a function that finds the items of files in some folders, and of all others that were loaded.
    /// </summary>
    /// <param name="folders">The paths of the folders.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The function. It returns <c>null</c> if there is no item.</returns>
    public Func<string, KnownItem?> GetFinder(IEnumerable<string> folders, ScanContext context)
    {
        ArgumentNullException.ThrowIfNull(folders);

        var structure = _structures.Get(context);
        foreach (var folder in folders)
        {
            structure.LoadFiles(new FolderScope(folder, false));
        }

        return path => structure.FindFile(path) ?? structure.FindOwnedFile(path);
    }

    /// <summary>
    /// Checks whether the item of a file is in another container than it would be if the file was new, or belongs to one that is gone.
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

        // An extra has an owner, not a folder. Stage 4 decides which version of a video that is.
        if (candidate.Kind == MediaKind.Extra)
        {
            return item.OwnerId.Equals(Guid.Empty)
                || isRemoved(item.OwnerId)
                || (structure.Find(item.OwnerId) is { IsVersion: false } owner && !IsSamePath(owner, candidate.Containers.FirstOrDefault(c => c.Kind == ContainerKind.ExtrasOwner)));
        }

        // What belonged to another item is one of its own now.
        if (!item.OwnerId.Equals(Guid.Empty))
        {
            return true;
        }

        return !IsSame(structure.GetParent(item), ContainerPaths.FindParent(result.File.Path, candidate.Containers))
            || (candidate.Kind == MediaKind.Episode && !IsInSeason(item, candidate, structure))
            || item.IsInMixedFolder != _carriers.IsInMixedFolder(result.File, candidate, context);
    }

    /// <summary>
    /// Finds out whether a file that is in the right folder has to follow it into something else, because what is around the folder has changed.
    /// Then it is enough to store the folder again.
    /// </summary>
    /// <param name="result">What the file is. It must not be misplaced itself.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The folder, or <c>null</c> if it is where it belongs.</returns>
    public ContainerKey? FindMisplacedFolder(IdentificationResult result, ScanContext context)
    {
        ArgumentNullException.ThrowIfNull(result);

        var candidate = result.Candidates[0];
        var structure = _structures.Get(context);
        if (candidate.Kind == MediaKind.Extra || result.File.KnownItemId is not { } id || structure.Find(id) is not { } item)
        {
            return null;
        }

        var folder = ContainerPaths.FindParent(result.File.Path, candidate.Containers);
        var (stored, found) = (structure.GetParent(item), folder);
        while (stored is not null && found is not null && IsSame(stored, found))
        {
            (stored, found) = (structure.GetParent(stored), ContainerPaths.FindOuter(found, candidate.Containers));
        }

        return stored is null && found is null ? null : folder;
    }

    private static bool IsSame(KnownItem? stored, ContainerKey? found)
        => IsSamePath(stored, found) && (found is null || ContainerTypes.GetKind(stored!.Type) == found.Kind);

    private static bool IsSamePath(KnownItem? stored, ContainerKey? found)
        => IdentityKey.FromOptionalPath(stored?.Path) == IdentityKey.FromOptionalPath(found?.Path);

    // An episode does not have to be in the folder of its season or series.
    private static bool IsInSeason(KnownItem item, IdentificationCandidate candidate, LibraryStructure structure)
    {
        var season = structure.Find(item.SeasonId);
        return IsSamePath(season, candidate.Containers.LastOrDefault(c => c.Kind == ContainerKind.Season))
            && (season is null || IsSamePath(structure.Find(season.ParentId), candidate.Containers.FirstOrDefault(c => c.Kind == ContainerKind.Series)));
    }
}
