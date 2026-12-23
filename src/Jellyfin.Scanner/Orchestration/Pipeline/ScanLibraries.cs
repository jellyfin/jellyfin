using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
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
    /// A folder that is in several libraries, also inside the folder of another one, is scanned with the type and options of the
    /// library that the rest of the server takes for it, whichever library is scanned. Otherwise each of them would turn the items
    /// of the others into its own. Not needed once libraries are type agnostic.
    /// <para>
    /// The folder with the playlists of the users is a library as well, although nobody has added it. It comes last, because the playlists
    /// list what is in the others. No other library may have its folder: it would take the playlists for new ones without an owner.
    /// </para>
    /// </remarks>
    /// <param name="ids">The IDs of the libraries. Empty for all.</param>
    /// <returns>The libraries. A folder that several of them have is only part of the first one.</returns>
    public IReadOnlyList<ScanLibrary> Get(IReadOnlyCollection<Guid> ids)
    {
        var paths = new HashSet<string>(IdentityKey.PathComparer);
        var libraries = GetLibraries();
        var playlistPaths = libraries.Where(l => l.IsPlaylists).SelectMany(l => l.Folder.PhysicalLocations).ToHashSet(IdentityKey.PathComparer);
        return libraries
            .Where(l => ids.Count == 0 || ids.Contains(l.Folder.Id))
            .Select(l => new ScanLibrary(
                l.Folder.Id,
                l.Folder.Name,
                l.Folder.PhysicalLocations
                    .Where(p => l.IsPlaylists || !playlistPaths.Contains(p))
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
    /// Gets the IDs of the libraries whose files a request scans.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>The IDs.</returns>
    public IReadOnlySet<Guid> GetIds(ScanRequest request)
    {
        if (request.Mode == ScanMode.Path)
        {
            return GetLibraries()
                .Select(l => l.Folder)
                .Where(f => request.LibraryIds.Count == 0 || request.LibraryIds.Contains(f.Id))
                .Where(f => f.PhysicalLocations.Any(l => request.RootPaths.Any(p => _fileSystem.AreEqual(l, p) || _fileSystem.ContainsSubPath(l, p))))
                .Select(f => f.Id)
                .ToHashSet();
        }

        return request.LibraryIds.Count > 0 ? request.LibraryIds.ToHashSet() : GetLibraries().Select(l => l.Folder.Id).ToHashSet();
    }

    /// <summary>
    /// Gets the libraries of items.
    /// </summary>
    /// <param name="itemIds">The IDs of the items.</param>
    /// <returns>The IDs. <see cref="Guid.Empty"/> stands for items that are in no library, such as people.</returns>
    public IReadOnlySet<Guid> GetIdsOfItems(IEnumerable<Guid> itemIds) => itemIds.SelectMany(GetLibraryIdsOfItem).ToHashSet();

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
