using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
    /// </remarks>
    /// <param name="ids">The IDs of the libraries. Empty for all.</param>
    /// <returns>The libraries. A folder that several of them have is only part of the first one.</returns>
    public IReadOnlyList<ScanLibrary> Get(IReadOnlyCollection<Guid> ids)
    {
        var paths = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var folders = GetFolders();
        return folders
            .Where(f => ids.Count == 0 || ids.Contains(f.Id))
            .Select(f => new ScanLibrary(
                f.Id,
                f.Name,
                f.PhysicalLocations
                    .Where(paths.Add)
                    .Select(p => (Path: p, Owner: GetOwner(folders, p) ?? f))
                    .Select(r => new LibraryScanRoot
                    {
                        LibraryId = f.Id,
                        Path = r.Path,
                        CollectionType = r.Owner.CollectionType,
                        LibraryOptions = _libraryManager.GetLibraryOptions(r.Owner)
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
            return GetFolders()
                .Where(f => request.LibraryIds.Count == 0 || request.LibraryIds.Contains(f.Id))
                .Where(f => f.PhysicalLocations.Any(l => request.RootPaths.Any(p => _fileSystem.AreEqual(l, p) || _fileSystem.ContainsSubPath(l, p))))
                .Select(f => f.Id)
                .ToHashSet();
        }

        return request.LibraryIds.Count > 0 ? request.LibraryIds.ToHashSet() : GetFolders().Select(f => f.Id).ToHashSet();
    }

    /// <summary>
    /// Gets the libraries of items.
    /// </summary>
    /// <param name="itemIds">The IDs of the items.</param>
    /// <returns>The IDs. <see cref="Guid.Empty"/> stands for items that are in no library, such as people.</returns>
    public IReadOnlySet<Guid> GetIdsOfItems(IEnumerable<Guid> itemIds) => itemIds.SelectMany(GetLibraryIdsOfItem).ToHashSet();

    // Like LibraryManager.GetTopFolderContentType: the first library with a type that has the top folder, or else the first one.
    private CollectionFolder? GetOwner(List<CollectionFolder> folders, string path)
    {
        var top = folders.SelectMany(f => f.PhysicalLocations)
            .Where(l => _fileSystem.AreEqual(l, path) || _fileSystem.ContainsSubPath(l, path))
            .MinBy(l => l.Length);
        var owners = folders.FindAll(f => top is not null && f.PhysicalLocations.Any(l => _fileSystem.AreEqual(l, top)));
        return owners.Find(f => f.CollectionType is not null) ?? owners.FirstOrDefault();
    }

    private List<CollectionFolder> GetFolders() => _libraryManager.GetUserRootFolder().Children.OfType<CollectionFolder>().ToList();

    private IEnumerable<Guid> GetLibraryIdsOfItem(Guid itemId)
    {
        if (_libraryManager.GetItemById(itemId) is not { } item)
        {
            return [];
        }

        return item is CollectionFolder ? [item.Id] : _libraryManager.GetCollectionFolders(item).Select(f => f.Id).DefaultIfEmpty(Guid.Empty);
    }
}
