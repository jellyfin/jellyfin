using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Jellyfin.Extensions;
using Jellyfin.Scanner.Aggregation.Stored;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;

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
    private readonly IFileSystem _fileSystem;

    /// <summary>
    /// Initializes a new instance of the <see cref="ExistingContainerFinder"/> class.
    /// </summary>
    /// <param name="structures">The structure of the libraries.</param>
    /// <param name="fileSystem">The file system.</param>
    public ExistingContainerFinder(LibraryStructures structures, IFileSystem fileSystem)
    {
        _structures = structures;
        _fileSystem = fileSystem;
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
    /// Finds a container of the library whose folder was renamed or moved, by its provider IDs.
    /// </summary>
    /// <param name="key">The container to find it for.</param>
    /// <param name="type">The type of the item.</param>
    /// <param name="providerIds">The provider IDs. One match is enough.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The item, or <c>null</c> if there is none.</returns>
    public BaseItem? FindMoved(ContainerKey key, Type type, IReadOnlyDictionary<string, string> providerIds, ScanContext context)
    {
        if (providerIds.Count == 0)
        {
            return null;
        }

        var ids = new Dictionary<string, string>(providerIds, StringComparer.OrdinalIgnoreCase);
        return TakeOver(
            _structures.Get(context).GetFolders(type).Where(f => f.ProviderIds.Any(i => !string.IsNullOrEmpty(i.Value) && ids.GetValueOrDefault(i.Key) == i.Value)),
            key,
            context);
    }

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

    private static bool IsAccessible(string path, ScanContext context)
    {
        try
        {
            return context.DirectoryService.IsAccessible(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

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

    // A folder on a drive that is offline is not gone.
    private bool IsFolderGone(string? path, ScanContext context)
    {
        if (string.IsNullOrEmpty(path))
        {
            return true;
        }

        if (context.DirectoryService.GetDirectory(path) is not null)
        {
            return false;
        }

        var rootPath = context.LibraryOptions.PathInfos.Select(p => p.Path).FirstOrDefault(p => _fileSystem.ContainsSubPath(p, path));
        return rootPath is null || IsAccessible(rootPath, context);
    }
}
