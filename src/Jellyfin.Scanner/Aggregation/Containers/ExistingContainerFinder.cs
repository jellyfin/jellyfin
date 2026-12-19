using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.Aggregation.Containers;

/// <summary>
/// Finds the containers the database already has. It only reads.
/// </summary>
/// <remarks>
/// The items come straight from the database and not from the cache of the library manager, so nobody else sees changes
/// made to them before Stage 3 puts them there.
/// <para>
/// A container that is not found by its path can still be there under its old path. It is only taken over if its old
/// folder is gone, because two folders can hold the same series, and only by one container per scan.
/// </para>
/// </remarks>
internal sealed class ExistingContainerFinder
{
    private readonly ConditionalWeakTable<FileScanScope, ConcurrentDictionary<Guid, ContainerKey>> _takenOver = new();
    private readonly ILibraryManager _libraryManager;
    private readonly IFileSystem _fileSystem;

    /// <summary>
    /// Initializes a new instance of the <see cref="ExistingContainerFinder"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager. Only used to read.</param>
    /// <param name="fileSystem">The file system.</param>
    public ExistingContainerFinder(ILibraryManager libraryManager, IFileSystem fileSystem)
    {
        _libraryManager = libraryManager;
        _fileSystem = fileSystem;
    }

    /// <summary>
    /// Finds a container by its path.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <param name="kind">The type of the item.</param>
    /// <returns>The item, or <c>null</c> if there is none.</returns>
    public BaseItem? FindByPath(string path, BaseItemKind kind)
    {
        var query = CreateQuery(kind);
        query.Path = path;
        query.OrderBy = [(ItemSortBy.DateCreated, SortOrder.Descending)];
        return _libraryManager.GetItemList(query) is [var item, ..] ? item : null;
    }

    /// <summary>
    /// Finds a container of the library whose folder was renamed or moved, by its provider IDs.
    /// </summary>
    /// <param name="key">The container to find it for.</param>
    /// <param name="kind">The type of the item.</param>
    /// <param name="providerIds">The provider IDs. One match is enough.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The item, or <c>null</c> if there is none.</returns>
    public BaseItem? FindMoved(ContainerKey key, BaseItemKind kind, IReadOnlyDictionary<string, string> providerIds, ScanContext context)
    {
        if (providerIds.Count == 0)
        {
            return null;
        }

        var query = CreateLibraryQuery(kind, context);
        query.HasAnyProviderId = new Dictionary<string, string>(providerIds, StringComparer.OrdinalIgnoreCase);
        return TakeOver(_libraryManager.GetItemList(query), key, context);
    }

    /// <summary>
    /// Finds a container of the library that has no folder, or no longer has it, by its name.
    /// </summary>
    /// <param name="key">The container to find it for.</param>
    /// <param name="kind">The type of the item.</param>
    /// <param name="name">The name.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The item, or <c>null</c> if there is none.</returns>
    public BaseItem? FindByName(ContainerKey key, BaseItemKind kind, string name, ScanContext context)
    {
        var query = CreateLibraryQuery(kind, context);
        query.Name = name;
        return TakeOver(_libraryManager.GetItemList(query), key, context);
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
    {
        var query = CreateQuery(BaseItemKind.Season);
        query.ParentId = seriesId;
        return TakeOver(_libraryManager.GetItemList(query).Where(s => s.IndexNumber == number), key, context);
    }

    private static InternalItemsQuery CreateQuery(BaseItemKind kind)
        => new()
        {
            IncludeItemTypes = [kind],
            GroupByPresentationUniqueKey = false,
            DtoOptions = new DtoOptions(true)
        };

    private static InternalItemsQuery CreateLibraryQuery(BaseItemKind kind, ScanContext context)
    {
        var query = CreateQuery(kind);
        query.ParentId = context.Root.LibraryId;
        query.Recursive = true;
        return query;
    }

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

    private BaseItem? TakeOver(IEnumerable<BaseItem> items, ContainerKey key, ScanContext context)
    {
        var takenOver = _takenOver.GetValue(context.Scope, _ => new ConcurrentDictionary<Guid, ContainerKey>());

        // Those without a folder first: the others are only left over until they are deleted.
        return items
            .Where(i => IsFolderGone(i.Path, context))
            .OrderBy(i => string.IsNullOrEmpty(i.Path) ? 0 : 1)
            .FirstOrDefault(i => takenOver.GetOrAdd(i.Id, key).Equals(key));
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
