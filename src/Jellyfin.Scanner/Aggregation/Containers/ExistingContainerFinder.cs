using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Jellyfin.Extensions;
using Jellyfin.Scanner.Aggregation.Stored;
using Jellyfin.Scanner.Identity;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Aggregation.Containers;

/// <summary>
/// Finds the containers the database already has. It only reads.
/// </summary>
/// <remarks>
/// The items come straight from the database and not from the cache of the library manager, so nobody else sees changes
/// made to them before Stage 3 puts them there. They are loaded together with the folders around them.
/// <para>
/// A container that is not found by its path can still be there under its old path. It is only taken over if its old
/// folder is gone, because two folders can hold the same series, and only by one container per scan.
/// </para>
/// </remarks>
internal sealed class ExistingContainerFinder
{
    private readonly ConditionalWeakTable<FileScanScope, ConcurrentDictionary<Guid, ContainerKey>> _takenOver = new();
    private readonly LibraryStructures _structures;
    private readonly IFileComparer _files;

    /// <summary>
    /// Initializes a new instance of the <see cref="ExistingContainerFinder"/> class.
    /// </summary>
    /// <param name="structures">The structure of the libraries.</param>
    /// <param name="files">Tells which folders are gone.</param>
    public ExistingContainerFinder(LibraryStructures structures, IFileComparer files)
    {
        _structures = structures;
        _files = files;
    }

    /// <summary>
    /// Finds a container by its path.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <param name="type">The type of the item.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The item, or <c>null</c> if there is none.</returns>
    public BaseItem? FindByPath(string path, Type type, ScanContext context)
    {
        var structure = _structures.Get(context);
        return structure.FindFolder(type, path) is { } folder ? structure.Load(folder) : null;
    }

    /// <summary>
    /// Finds a container of the library whose folder was renamed or moved.
    /// </summary>
    /// <param name="key">The container to find it for.</param>
    /// <param name="item">The carrier of the container, with its provider IDs.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The item, or <c>null</c> if there is none.</returns>
    public BaseItem? FindMoved(ContainerKey key, BaseItem item, ScanContext context)
        => TakeOver(_structures.Get(context).FindSame(ItemIdentity.FromItem(item)), key, context);

    /// <summary>
    /// Finds a container of the library that has no folder, or no longer has it, by its name.
    /// </summary>
    /// <param name="key">The container to find it for.</param>
    /// <param name="type">The type of the item.</param>
    /// <param name="name">The name.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The item, or <c>null</c> if there is none.</returns>
    public BaseItem? FindByName(ContainerKey key, Type type, string name, ScanContext context)
    {
        var cleanName = name.GetCleanValue();
        return TakeOver(_structures.Get(context).GetFolders(type).Where(f => string.Equals(f.CleanName, cleanName, StringComparison.Ordinal)), key, context);
    }

    /// <summary>
    /// Finds a season that has no folder, or no longer has it, by its number.
    /// </summary>
    /// <param name="key">The container to find it for.</param>
    /// <param name="seriesId">The ID of the series.</param>
    /// <param name="number">The season number, or <c>null</c> for the season of the episodes without one.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The item, or <c>null</c> if there is none.</returns>
    public BaseItem? FindSeason(ContainerKey key, Guid seriesId, int? number, ScanContext context)
        => TakeOver(_structures.Get(context).GetSeasons(seriesId).Where(s => s.IndexNumber == number), key, context);

    private BaseItem? TakeOver(IEnumerable<KnownItem> items, ContainerKey key, ScanContext context)
    {
        var takenOver = _takenOver.GetValue(context.Scope, _ => new ConcurrentDictionary<Guid, ContainerKey>());

        // Those without a folder first: the others are only left over until they are deleted.
        var found = items
            .Where(i => IsFolderGone(i.Path, context))
            .OrderBy(i => i.Path is null ? 0 : 1)
            .FirstOrDefault(i => takenOver.GetOrAdd(i.ItemId, key).Equals(key));
        return found is null ? null : _structures.Get(context).Load(found);
    }

    private bool IsFolderGone(string? path, ScanContext context)
        => _files.IsFolderGone(path, context.LibraryOptions.PathInfos.Select(p => p.Path), context.DirectoryService);
}
