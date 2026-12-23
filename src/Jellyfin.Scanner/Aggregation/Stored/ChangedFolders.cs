using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Scanner.Aggregation.Containers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Aggregation.Stored;

/// <summary>
/// Finds the stored files around which a folder can have become something else. An album, for example, is an artist as soon as there is an
/// album in it, and then its songs are no longer in an album.
/// </summary>
/// <remarks>
/// What a folder is depends on everything in it, but looking at all of it would take as long as the first scan. So a few files show what
/// the folders above a change are now, and the others are only needed below those that are not what is stored.
/// </remarks>
internal sealed class ChangedFolders
{
    private readonly LibraryStructures _structures;

    /// <summary>
    /// Initializes a new instance of the <see cref="ChangedFolders"/> class.
    /// </summary>
    /// <param name="structures">The structure of the libraries.</param>
    public ChangedFolders(LibraryStructures structures)
    {
        _structures = structures;
    }

    /// <summary>
    /// Gets the files that show what the folders above a change are now, and those that a change below them can affect.
    /// </summary>
    /// <param name="changedFolders">The folders with new, changed or deleted files.</param>
    /// <param name="outdatedIds">The IDs of the containers whose own metadata changed.</param>
    /// <param name="isRemoved">Tells whether the file of an item is gone.</param>
    /// <param name="results">The files that were looked at already.</param>
    /// <param name="contexts">The contexts of the library.</param>
    /// <returns>The paths of the files.</returns>
    public IReadOnlyList<string> GetNearbyFiles(
        IReadOnlyCollection<string> changedFolders,
        IReadOnlyCollection<Guid> outdatedIds,
        Func<Guid, bool> isRemoved,
        IReadOnlyCollection<IdentificationResult> results,
        IReadOnlyList<ScanContext> contexts)
    {
        // Most scans find no changes. They do not need the structure, which has all folders and files of the library.
        if (contexts.Count == 0 || changedFolders.Count + outdatedIds.Count == 0 || _structures.Get(contexts[0]) is not { IsEmpty: false } structure)
        {
            return [];
        }

        var roots = GetRoots(contexts);
        var folders = changedFolders
            .Concat(outdatedIds.Select(id => structure.Find(id)?.Path).OfType<string>())
            .SelectMany(f => GetFolders(f, roots))
            .ToHashSet(IdentityKey.PathComparer);
        if (folders.Count == 0)
        {
            return [];
        }

        foreach (var folder in folders.Concat(roots))
        {
            structure.LoadFiles(new FolderScope(folder, false));
        }

        // An episode without a folder of its own can be in a series or season that has one, wherever that is.
        var files = GetFiles()
            .Where(f => Path.GetDirectoryName(f.Path) is { } folder && (folders.Contains(folder) || (roots.Contains(folder) && !f.SeasonId.Equals(Guid.Empty))))
            .Select(f => f.Path!)
            .ToList();

        var shown = results.Where(r => !IsExtra(r)).Select(r => r.File.Path)
            .Concat(files)
            .SelectMany(f => GetFolders(Path.GetDirectoryName(f), roots))
            .ToHashSet(IdentityKey.PathComparer);
        var hidden = folders.Where(f => !shown.Contains(f)).ToHashSet(IdentityKey.PathComparer);
        if (hidden.Count > 0)
        {
            LoadOutermost(hidden, roots, structure);
            foreach (var file in GetFiles().Select(f => f.Path!))
            {
                // One file shows all folders above it.
                var above = GetFolders(Path.GetDirectoryName(file), roots).ToList();
                if (above.Exists(hidden.Contains))
                {
                    files.Add(file);
                    hidden.ExceptWith(above);
                }
            }
        }

        return Remove(files, results);

        IEnumerable<KnownItem> GetFiles() => structure.GetFiles().Where(f => f.OwnerId.Equals(Guid.Empty) && !isRemoved(f.ItemId));
    }

    /// <summary>
    /// Gets the files below folders that are something else than what is stored.
    /// </summary>
    /// <param name="results">The files that were looked at already.</param>
    /// <param name="contexts">The contexts of the library.</param>
    /// <returns>The paths of the files.</returns>
    public IReadOnlyList<string> GetFilesOfChanged(IReadOnlyCollection<IdentificationResult> results, IReadOnlyList<ScanContext> contexts)
    {
        if (contexts.Count == 0 || results.Count == 0 || _structures.Get(contexts[0]) is not { IsEmpty: false } structure)
        {
            return [];
        }

        var roots = GetRoots(contexts);
        var kinds = new Dictionary<string, HashSet<ContainerKind>>(IdentityKey.PathComparer);
        foreach (var result in results.Where(r => !IsExtra(r)))
        {
            foreach (var folder in GetFolders(Path.GetDirectoryName(result.File.Path), roots))
            {
                if (!kinds.TryGetValue(folder, out var found))
                {
                    kinds[folder] = found = [];
                }

                found.UnionWith(result.Candidates[0].Containers.Where(c => IdentityKey.PathComparer.Equals(c.Path, folder)).Select(c => c.Kind));
            }
        }

        var changed = kinds.Where(k => IsChanged(k.Value, structure.GetFolderKinds(k.Key))).Select(k => k.Key).ToHashSet(IdentityKey.PathComparer);
        if (changed.Count == 0)
        {
            return [];
        }

        LoadOutermost(changed, roots, structure);
        return Remove(structure.GetFiles().Where(f => GetFolders(Path.GetDirectoryName(f.Path), roots).Any(changed.Contains)).Select(f => f.Path!), results);
    }

    private static void LoadOutermost(HashSet<string> folders, HashSet<string> roots, LibraryStructure structure)
    {
        foreach (var folder in folders.Where(f => !GetFolders(Path.GetDirectoryName(f), roots).Any(folders.Contains)))
        {
            structure.LoadFiles(new FolderScope(folder));
        }
    }

    private static bool IsExtra(IdentificationResult result) => result.Candidates[0].Kind == MediaKind.Extra;

    // Not every file in a folder has it as a container. It is only none if that is true for all of them.
    private static bool IsChanged(HashSet<ContainerKind> found, HashSet<ContainerKind> stored)
        => found.Count > 0 ? !found.IsSubsetOf(stored) : stored.Count > 0;

    private static List<string> Remove(IEnumerable<string> files, IEnumerable<IdentificationResult> results)
    {
        var looked = results.Select(r => r.File.Path).ToHashSet(IdentityKey.PathComparer);
        return files.Where(looked.Add).ToList();
    }

    private static HashSet<string> GetRoots(IEnumerable<ScanContext> contexts)
        => contexts.Select(c => Path.TrimEndingDirectorySeparator(c.Root.Path)).ToHashSet(IdentityKey.PathComparer);

    // The folder and those above it, up to the root of the library.
    private static IEnumerable<string> GetFolders(string? folder, HashSet<string> roots)
    {
        for (; !string.IsNullOrEmpty(folder) && !roots.Contains(folder); folder = Path.GetDirectoryName(folder))
        {
            yield return folder;
        }
    }
}
