using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Scanner.Aggregation.Containers;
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
/// Without it, every file and every folder would need queries of its own. All folders are loaded, because a moved one can have been
/// anywhere. Files are only loaded where the scan looks for them: there are many more of them, and a scan is often about a single folder.
/// </remarks>
internal sealed class LibraryStructure
{
    /// <summary>
    /// How many folders are loaded at once. They are sorted by path, so that a folder comes with what is in it.
    /// </summary>
    internal const int FoldersPerQuery = 100;

    private static readonly FolderScope _wholeLibrary = new(string.Empty);

    private readonly Guid _libraryId;
    private readonly IKnownItemIndex _items;
    private readonly ILibraryManager _libraryManager;
    private readonly Dictionary<Guid, KnownItem> _foldersById;
    private readonly ILookup<(string Type, IdentityKey Path), KnownItem> _foldersByPath;
    private readonly ILookup<string, KnownItem> _foldersByType;
    private readonly ILookup<Guid, KnownItem> _seasonsBySeries;
    private readonly Dictionary<Guid, int> _positions;
    private readonly List<Guid> _sortedFolderIds;
    private readonly OnDemand<int, Dictionary<Guid, BaseItem>> _folders = new();
    private readonly OnDemand<FolderScope, LoadedFiles> _filesByScope = new();
    private readonly ConcurrentQueue<LoadedFiles> _files = new();

    // Only needed once there is a new folder.
    private readonly Lazy<IdentityIndex<KnownItem>> _identities;

    private volatile bool _hasAllFiles;

    // The folders of which everything was loaded.
    private readonly ConcurrentDictionary<string, bool> _loadedFolders = new(IdentityKey.PathComparer);

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryStructure"/> class.
    /// </summary>
    /// <param name="libraryId">The ID of the library.</param>
    /// <param name="items">Reads where the items are.</param>
    /// <param name="libraryManager">The library manager. Only used to read.</param>
    /// <param name="identities">Tells which items are the same.</param>
    public LibraryStructure(Guid libraryId, IKnownItemIndex items, ILibraryManager libraryManager, IItemIdentityService identities)
    {
        _libraryId = libraryId;
        _items = items;
        _libraryManager = libraryManager;
        var folders = items.GetFolders(libraryId).DistinctBy(i => i.ItemId).ToList();
        _foldersById = folders.ToDictionary(i => i.ItemId);
        _foldersByPath = folders.Where(i => !string.IsNullOrEmpty(i.Path)).ToLookup(i => (i.Type, IdentityKey.FromPath(i.Path!)));
        _foldersByType = folders.Where(i => i.IsInLibrary).ToLookup(i => i.Type, StringComparer.Ordinal);
        _seasonsBySeries = folders.Where(i => i.Type == typeof(Season).FullName).ToLookup(i => i.ParentId);

        // A season without a folder is loaded with its series.
        _sortedFolderIds = folders.OrderBy(i => i.Path ?? Find(i.ParentId)?.Path, IdentityKey.PathComparer).Select(i => i.ItemId).ToList();
        _positions = _sortedFolderIds.Select((id, index) => (id, index)).ToDictionary(i => i.id, i => i.index);
        _identities = new(() => identities.CreateIndex(folders.Where(i => i.IsInLibrary), ItemIdentity.FromKnownItem));
    }

    /// <summary>
    /// Gets a value indicating whether the library has no files yet.
    /// </summary>
    public bool IsEmpty => _hasAllFiles && _files.All(f => f.ById.Count == 0);

    /// <summary>
    /// Loads the files of a folder, unless they are there already.
    /// </summary>
    /// <param name="scope">The folder, or <c>null</c> for the whole library.</param>
    public void LoadFiles(FolderScope? scope)
    {
        if (!_hasAllFiles && (scope is null || !IsLoaded(scope.Path)))
        {
            _filesByScope.Get(
                scope ?? _wholeLibrary,
                _ =>
                {
                    var files = Add(_items.GetFiles(_libraryId, scope));
                    _hasAllFiles |= scope is null;
                    if (scope is { IncludesSubfolders: true })
                    {
                        _loadedFolders[scope.Path] = true;
                    }

                    return files;
                });
        }
    }

    /// <summary>
    /// Loads the files that belong to items, unless they are there already.
    /// </summary>
    /// <param name="ownerIds">The IDs of the items.</param>
    public void LoadOwnedFiles(IReadOnlyCollection<Guid> ownerIds)
    {
        if (!_hasAllFiles)
        {
            Add(_items.GetOwned(ownerIds));
        }
    }

    /// <summary>
    /// Finds a folder by its ID, or a file among those that were loaded.
    /// </summary>
    /// <param name="id">The ID.</param>
    /// <returns>The item, or <c>null</c> if it is not there.</returns>
    public KnownItem? Find(Guid id) => _foldersById.GetValueOrDefault(id) ?? _files.Select(f => f.ById.GetValueOrDefault(id)).FirstOrDefault(i => i is not null);

    /// <summary>
    /// Checks whether an item has an ID. It can be anywhere in the library, whatever was loaded.
    /// </summary>
    /// <param name="id">The ID.</param>
    /// <returns><c>true</c> if one does.</returns>
    public bool IsUsed(Guid id) => Find(id) is not null || (!_hasAllFiles && _libraryManager.GetItemIds(CreateQuery([id])).Count > 0);

    /// <summary>
    /// Finds the item of a file that was loaded. The file of an item that belongs to another one, such as a version, is not found.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <returns>The item, or <c>null</c> if there is none.</returns>
    public KnownItem? FindFile(string path) => _files.SelectMany(f => f.ByPath[path]).Where(i => i.OwnerId.Equals(Guid.Empty)).MaxBy(i => i.DateCreated);

    /// <summary>
    /// Finds the item of an extra or a part that was loaded.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <returns>The item, or <c>null</c> if there is none.</returns>
    public KnownItem? FindOwnedFile(string path)
        => _files.SelectMany(f => f.ByPath[path]).Where(i => !i.IsVersion && !i.OwnerId.Equals(Guid.Empty)).MaxBy(i => i.DateCreated);

    /// <summary>
    /// Gets the files that were loaded, without the versions of other ones.
    /// </summary>
    /// <returns>The items of the files.</returns>
    public IEnumerable<KnownItem> GetFiles() => _files.SelectMany(f => f.ById.Values).Where(i => !i.IsVersion && !string.IsNullOrEmpty(i.Path));

    /// <summary>
    /// Gets the files of the extras and parts of an item that were loaded. If the item is deleted, one of its versions takes its place, which Stage 4
    /// takes care of.
    /// </summary>
    /// <param name="ownerId">The ID of the item.</param>
    /// <returns>The items of the files.</returns>
    public IEnumerable<KnownItem> GetOwnedFiles(Guid ownerId) => _files.SelectMany(f => f.ByOwner[ownerId]).DistinctBy(i => i.ItemId);

    /// <summary>
    /// Finds a folder.
    /// </summary>
    /// <param name="type">The type of the item.</param>
    /// <param name="path">The path.</param>
    /// <returns>The item that was added last, or <c>null</c> if there is none.</returns>
    public KnownItem? FindFolder(Type type, string path) => _foldersByPath[(type.FullName!, IdentityKey.FromPath(path))].MaxBy(i => i.DateCreated);

    /// <summary>
    /// Gets what a folder is stored as. There can be more than one item for it, until those that are no longer needed are deleted.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <returns>The kinds. Empty if the folder is not stored.</returns>
    public HashSet<ContainerKind> GetFolderKinds(string path)
        => ContainerTypes.All.Select(t => FindFolder(t, path)).OfType<KnownItem>().Select(f => ContainerTypes.GetKind(f.Type)).ToHashSet();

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

    private bool IsLoaded(string? path)
    {
        for (; !_loadedFolders.IsEmpty && !string.IsNullOrEmpty(path); path = System.IO.Path.GetDirectoryName(path))
        {
            if (_loadedFolders.ContainsKey(path))
            {
                return true;
            }
        }

        return false;
    }

    private static InternalItemsQuery CreateQuery(Guid[] ids)
        => new()
        {
            ItemIds = ids,
            IncludeOwnedItems = true,
            IncludeAlternateVersions = true,
            GroupByPresentationUniqueKey = false,
            DtoOptions = new DtoOptions(true)
        };

    private Dictionary<Guid, BaseItem> LoadFolders(int part)
        => _libraryManager
            .GetItemList(CreateQuery(_sortedFolderIds.Skip(part * FoldersPerQuery).Take(FoldersPerQuery).ToArray()))
            .DistinctBy(i => i.Id)
            .ToDictionary(i => i.Id);

    private LoadedFiles Add(IReadOnlyList<KnownItem> items)
    {
        var files = new LoadedFiles(
            items.DistinctBy(i => i.ItemId).ToDictionary(i => i.ItemId),
            items.Where(i => i.Path is not null).ToLookup(i => i.Path!, IdentityKey.PathComparer),
            items.Where(i => i is { IsVersion: false, Path: not null } && !i.OwnerId.Equals(Guid.Empty)).ToLookup(i => i.OwnerId));
        _files.Enqueue(files);
        return files;
    }

    private sealed record LoadedFiles(Dictionary<Guid, KnownItem> ById, ILookup<string, KnownItem> ByPath, ILookup<Guid, KnownItem> ByOwner);
}
