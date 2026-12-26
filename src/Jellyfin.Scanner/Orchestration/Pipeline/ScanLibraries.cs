using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.FileScan;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.Orchestration.Pipeline;

/// <summary>
/// Finds the libraries that a request is about.
/// </summary>
internal sealed class ScanLibraries
{
    private readonly ILibraryManager _libraryManager;
    private readonly IFileSystem _fileSystem;

    /// <summary>
    /// Initializes a new instance of the <see cref="ScanLibraries"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="fileSystem">The file system.</param>
    public ScanLibraries(ILibraryManager libraryManager, IFileSystem fileSystem)
    {
        _libraryManager = libraryManager;
        _fileSystem = fileSystem;
        UpdateLibraryFolders = cancellationToken => _libraryManager.ValidateTopLibraryFolders(cancellationToken);
    }

    /// <summary>
    /// Gets or sets the function that stores the libraries themselves and their root folders, as they are configured now.
    /// </summary>
    internal Func<CancellationToken, Task> UpdateLibraryFolders { get; set; }

    /// <summary>
    /// Gets the libraries with all their roots.
    /// </summary>
    /// <remarks>
    /// A folder that is in several libraries, also inside the folder of another one, is only scanned once, by the library that the rest of the
    /// server takes for it and with its type and options. Otherwise each of them would turn the items of the others into its own. If another
    /// library with the folder is asked for, that one is there as well, with all of its folders.
    /// <para>
    /// The folder with the playlists of the users is a library as well, although nobody has added it. It comes last, because the playlists
    /// list what is in the others. No other library may have its folder: it would take the playlists for new ones without an owner.
    /// </para>
    /// </remarks>
    /// <param name="ids">The IDs of the libraries. Empty for all.</param>
    /// <returns>The libraries. A folder that several of them have is only part of one of them.</returns>
    public IReadOnlyList<ScanLibrary> Get(IReadOnlyCollection<Guid> ids)
    {
        var paths = new HashSet<string>(IdentityKey.PathComparer);
        var libraries = GetLibraries();
        var playlistPaths = libraries.Where(l => l.IsPlaylists).SelectMany(l => l.Folder.PhysicalLocations).ToHashSet(IdentityKey.PathComparer);
        var locations = libraries.Where(l => !l.IsPlaylists).SelectMany(l => l.Folder.PhysicalLocations).ToList();
        var scannedIds = AddThoseWithTheFolders(ids, libraries);
        return libraries
            .Where(l => ids.Count == 0 || scannedIds.Contains(l.Folder.Id))
            .Select(l => new ScanLibrary(
                l.Folder.Id,
                l.Folder.Name,
                l.Folder.PhysicalLocations
                    .Where(p => l.IsPlaylists || !(playlistPaths.Contains(p) || SharedFolders.IsInOther(p, locations, _fileSystem)))
                    .Where(p => l.IsPlaylists || GetLibraryWithItems(libraries, p) == l)
                    .Where(paths.Add)
                    .Select(p => (Path: p, Owner: l.IsPlaylists ? l : GetOwner(libraries, p) ?? l))
                    .Select(r => new LibraryScanRoot
                    {
                        LibraryId = l.Folder.Id,
                        Path = r.Path,
                        CollectionType = r.Owner.Type,
                        FolderId = l.IsPlaylists ? l.Folder.Id : null,
                        LibraryOptions = _libraryManager.GetLibraryOptions(r.Owner.Folder)
                    })
                    .ToList()))
            .ToList();
    }

    /// <summary>
    /// Gets the folders of some libraries, whichever library scans them.
    /// </summary>
    /// <param name="ids">The IDs of the libraries.</param>
    /// <returns>The paths.</returns>
    public IReadOnlyList<string> GetFolders(IReadOnlyCollection<Guid> ids)
        => GetLibraries().Where(l => ids.Contains(l.Folder.Id)).SelectMany(l => l.Folder.PhysicalLocations).ToList();

    /// <summary>
    /// Gets the IDs of the libraries whose files a request scans.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>The IDs.</returns>
    public IReadOnlySet<Guid> GetIds(ScanRequest request)
    {
        var libraries = GetLibraries();
        var ids = AddThoseWithTheFolders(request.LibraryIds, libraries);
        if (request.Mode == ScanMode.ScanPaths)
        {
            return libraries
                .Select(l => l.Folder)
                .Where(f => ids.Count == 0 || ids.Contains(f.Id))
                .Where(f => f.PhysicalLocations.Any(l => request.RootPaths.Any(p => _fileSystem.AreEqual(l, p) || _fileSystem.ContainsSubPath(l, p))))
                .Select(f => f.Id)
                .ToHashSet();
        }

        return ids.Count > 0 ? ids : libraries.Select(l => l.Folder.Id).ToHashSet();
    }

    /// <summary>
    /// Gets the libraries of items.
    /// </summary>
    /// <param name="itemIds">The IDs of the items.</param>
    /// <returns>The IDs. <see cref="Guid.Empty"/> stands for items that are in no library, such as people.</returns>
    public IReadOnlySet<Guid> GetIdsOfItems(IEnumerable<Guid> itemIds) => itemIds.SelectMany(GetLibraryIdsOfItem).ToHashSet();

    /// <summary>
    /// Updates the libraries if one of them has a folder inside that of another one that has no item. Only a scan stores such a folder, so
    /// nobody knew it before. The scan can also have made something else of it.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task UpdateInnerFoldersAsync(CancellationToken cancellationToken)
    {
        var folders = _libraryManager.GetUserRootFolder().Children.OfType<CollectionFolder>().ToList();
        var locations = folders.SelectMany(f => f.PhysicalLocations).ToList();
        if (folders.Exists(f => f.PhysicalLocations.Any(p => SharedFolders.IsInOther(p, locations, _fileSystem) && !f.GetPhysicalFolders().Any(i => _fileSystem.AreEqual(i.Path, p)))))
        {
            await UpdateLibraryFolders(cancellationToken).ConfigureAwait(false);
        }
    }

    private HashSet<Guid> AddThoseWithTheFolders(IReadOnlyCollection<Guid> ids, List<Library> libraries)
        => SharedFolders.AddThoseWithTheFolders(ids, libraries.SelectMany(l => l.Folder.PhysicalLocations.Select(p => (l.Folder.Id, p))).ToList(), _fileSystem);

    // Something new in a folder is linked to all libraries that have it. But what was stored before a library got the folder is not linked to
    // that one, which would take it for new, and replace what users have edited.
    private Library? GetLibraryWithItems(List<Library> libraries, string path)
    {
        var candidates = libraries.FindAll(l => !l.IsPlaylists && l.Folder.PhysicalLocations.Any(p => _fileSystem.AreEqual(p, path)));
        return candidates.Count < 2 ? candidates.FirstOrDefault() : candidates.MaxBy(CountItems);

        int CountItems(Library library)
        {
            var folder = (library.Folder as CollectionFolder)?.GetPhysicalFolders().FirstOrDefault(f => _fileSystem.AreEqual(f.Path, path));
            return folder is null ? 0 : _libraryManager.GetItemIds(new InternalItemsQuery { AncestorIds = [library.Folder.Id], TopParentIds = [folder.Id], GroupByPresentationUniqueKey = false }).Count;
        }
    }

    // Like LibraryManager.GetTopFolderContentType: the first library with a type that has the top folder, or else the first one.
    private Library? GetOwner(List<Library> libraries, string path)
    {
        var top = libraries.SelectMany(l => l.Folder.PhysicalLocations)
            .Where(l => _fileSystem.AreEqual(l, path) || _fileSystem.ContainsSubPath(l, path))
            .MinBy(l => l.Length);
        var owners = libraries.FindAll(o => top is not null && o.Folder.PhysicalLocations.Any(l => _fileSystem.AreEqual(l, top)));
        return owners.Find(o => o.Type is not null) ?? owners.FirstOrDefault();
    }

    private List<Library> GetLibraries()
    {
        var folders = _libraryManager.GetUserRootFolder().Children.OfType<CollectionFolder>().Select(f => new Library(f, f.CollectionType, false));
        var playlists = _libraryManager.GetItemIds(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.PlaylistsFolder] })
            .Select(_libraryManager.GetItemById)
            .OfType<BasePluginFolder>()
            .Select(f => new Library(f, f.CollectionType, true));
        return [.. folders, .. playlists];
    }

    private IEnumerable<Guid> GetLibraryIdsOfItem(Guid itemId)
    {
        if (_libraryManager.GetItemById(itemId) is not { } item)
        {
            return [];
        }

        if ((item is BasePluginFolder || item.ParentId.Equals(Guid.Empty) ? item : _libraryManager.GetItemById(item.ParentId)) is BasePluginFolder { CollectionType: CollectionType.playlists } playlists)
        {
            return [playlists.Id];
        }

        return item is CollectionFolder ? [item.Id] : _libraryManager.GetCollectionFolders(item).Select(f => f.Id).DefaultIfEmpty(Guid.Empty);
    }

    /// <summary>
    /// A library.
    /// </summary>
    /// <param name="Folder">The item that stands for it.</param>
    /// <param name="Type">The type of its content.</param>
    /// <param name="IsPlaylists">Whether it is the folder in which the server keeps the playlists of its users.</param>
    private sealed record Library(Folder Folder, CollectionType? Type, bool IsPlaylists);
}
