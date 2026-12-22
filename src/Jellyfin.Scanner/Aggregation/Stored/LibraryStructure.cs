using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Scanner.Identity;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Aggregation.Stored;

/// <summary>
/// Where everything in a library was stored when the scan got to it. Safe for use by several threads.
/// </summary>
/// <remarks>
/// Without it, every file and every folder would need queries of its own.
/// </remarks>
internal sealed class LibraryStructure
{
    /// <summary>
    /// How many folders are loaded at once. They are sorted by path, so that a folder comes with what is in it.
    /// </summary>
    internal const int FoldersPerQuery = 100;

    private readonly ILibraryManager _libraryManager;
    private readonly Dictionary<Guid, KnownItem> _byId;
    private readonly ILookup<string, KnownItem> _filesByPath;
    private readonly ILookup<(string Type, IdentityKey Path), KnownItem> _foldersByPath;
    private readonly ILookup<string, KnownItem> _foldersByType;
    private readonly ILookup<Guid, KnownItem> _seasonsBySeries;
    private readonly ILookup<Guid, KnownItem> _filesByOwner;
    private readonly Dictionary<Guid, int> _positions;
    private readonly List<Guid> _sortedFolderIds;
    private readonly OnDemand<int, Dictionary<Guid, BaseItem>> _folders = new();

    // Only needed once there is a new folder.
    private readonly Lazy<IdentityIndex<KnownItem>> _identities;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryStructure"/> class.
    /// </summary>
    /// <param name="items">Everything in the library, and all folders of the server.</param>
    /// <param name="libraryManager">The library manager. Only used to read.</param>
    /// <param name="identities">Tells which items are the same.</param>
    public LibraryStructure(IReadOnlyList<KnownItem> items, ILibraryManager libraryManager, IItemIdentityService identities)
    {
        _libraryManager = libraryManager;
        _byId = items.DistinctBy(i => i.ItemId).ToDictionary(i => i.ItemId);

        var folders = _byId.Values.Where(i => i.IsFolder).ToList();
        _filesByPath = _byId.Values.Where(i => !i.IsFolder && i.Path is not null).ToLookup(i => i.Path!, IdentityKey.PathComparer);
        _filesByOwner = _byId.Values.Where(i => i is { IsFolder: false, IsVersion: false, Path: not null } && !i.OwnerId.Equals(Guid.Empty)).ToLookup(i => i.OwnerId);
        _foldersByPath = folders.Where(i => !string.IsNullOrEmpty(i.Path)).ToLookup(i => (i.Type, IdentityKey.FromPath(i.Path!)));
        _foldersByType = folders.Where(i => i.IsInLibrary).ToLookup(i => i.Type, StringComparer.Ordinal);
        _seasonsBySeries = folders.Where(i => i.Type == typeof(Season).FullName).ToLookup(i => i.ParentId);

        // A season without a folder is loaded with its series.
        _sortedFolderIds = folders.OrderBy(i => i.Path ?? Find(i.ParentId)?.Path, IdentityKey.PathComparer).Select(i => i.ItemId).ToList();
        _positions = _sortedFolderIds.Select((id, index) => (id, index)).ToDictionary(i => i.id, i => i.index);
        _identities = new(() => identities.CreateIndex(folders.Where(i => i.IsInLibrary), ItemIdentity.FromKnownItem));
    }

    /// <summary>
    /// Finds an item by its ID.
    /// </summary>
    /// <param name="id">The ID.</param>
    /// <returns>The item, or <c>null</c> if the library does not have it.</returns>
    public KnownItem? Find(Guid id) => _byId.GetValueOrDefault(id);

    /// <summary>
    /// Finds the item of a file. The file of an item that belongs to another one, such as a version, is not found.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <returns>The item, or <c>null</c> if there is none.</returns>
    public KnownItem? FindFile(string path) => _filesByPath[path].Where(i => i.OwnerId.Equals(Guid.Empty)).MaxBy(i => i.DateCreated);

    /// <summary>
    /// Gets the files of the extras and parts of an item. If the item is deleted, one of its versions takes its place, which Stage 4
    /// takes care of.
    /// </summary>
    /// <param name="ownerId">The ID of the item.</param>
    /// <returns>The items of the files.</returns>
    public IEnumerable<KnownItem> GetOwnedFiles(Guid ownerId) => _filesByOwner[ownerId];

    /// <summary>
    /// Finds a folder.
    /// </summary>
    /// <param name="type">The type of the item.</param>
    /// <param name="path">The path.</param>
    /// <returns>The item that was added last, or <c>null</c> if there is none.</returns>
    public KnownItem? FindFolder(Type type, string path) => _foldersByPath[(type.FullName!, IdentityKey.FromPath(path))].MaxBy(i => i.DateCreated);

    /// <summary>
    /// Gets the folders of the library that have a type.
    /// </summary>
    /// <param name="type">The type of the items.</param>
    /// <returns>The folders.</returns>
    public IEnumerable<KnownItem> GetFolders(Type type) => _foldersByType[type.FullName!];

    /// <summary>
    /// Finds the folders of the library that are the same as another one, wherever they are.
    /// </summary>
    /// <param name="identity">What is known about the other folder.</param>
    /// <returns>The folders, the best match first.</returns>
    public IEnumerable<KnownItem> FindSame(ItemIdentity identity) => _identities.Value.Find(identity).Select(m => m.Item);

    /// <summary>
    /// Gets the seasons of a series.
    /// </summary>
    /// <param name="seriesId">The ID of the series.</param>
    /// <returns>The seasons.</returns>
    public IEnumerable<KnownItem> GetSeasons(Guid seriesId) => _seasonsBySeries[seriesId];

    /// <summary>
    /// Gets the folder that an item is in.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns>The folder, or <c>null</c> if the item is directly in the library.</returns>
    public KnownItem? GetParent(KnownItem item)
        => Find(item.ParentId) is { } parent && Find(parent.ParentId)?.Type != typeof(AggregateFolder).FullName ? parent : null;

    /// <summary>
    /// Loads a folder, and those around it with the same query. Everybody gets the same object.
    /// </summary>
    /// <param name="folder">The folder.</param>
    /// <returns>The item, or <c>null</c> if it is gone by now.</returns>
    public BaseItem? Load(KnownItem folder)
        => _positions.TryGetValue(folder.ItemId, out var position)
            ? _folders.Get(position / FoldersPerQuery, LoadFolders).GetValueOrDefault(folder.ItemId)
            : null;

    private Dictionary<Guid, BaseItem> LoadFolders(int part)
        => _libraryManager
            .GetItemList(new InternalItemsQuery
            {
                ItemIds = _sortedFolderIds.Skip(part * FoldersPerQuery).Take(FoldersPerQuery).ToArray(),
                IncludeOwnedItems = true,
                IncludeAlternateVersions = true,
                GroupByPresentationUniqueKey = false,
                DtoOptions = new DtoOptions(true)
            })
            .DistinctBy(i => i.Id)
            .ToDictionary(i => i.Id);
}
