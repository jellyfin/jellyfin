using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Orchestration.Pipeline;
using Jellyfin.Scanner.Orchestration.Queue;
using Jellyfin.Scanner.Persistence;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.Orchestration.Modes;

/// <summary>
/// <see cref="ScanMode.MetadataOnly"/> and <see cref="ScanMode.ImagesOnly"/>: takes the items from the database instead of the disk.
/// Includes everything in a requested container.
/// </summary>
internal sealed class StoredItemSource : ISubtreeSource
{
    private readonly ILibraryManager _libraryManager;
    private readonly IFileSystem _fileSystem;
    private readonly ScanLibraries _libraries;
    private readonly StoredItemReader _storedItems;

    /// <summary>
    /// Initializes a new instance of the <see cref="StoredItemSource"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="libraries">The libraries.</param>
    /// <param name="storedItems">The stored items.</param>
    public StoredItemSource(ILibraryManager libraryManager, IFileSystem fileSystem, ScanLibraries libraries, StoredItemReader storedItems)
    {
        _libraryManager = libraryManager;
        _fileSystem = fileSystem;
        _libraries = libraries;
        _storedItems = storedItems;
    }

    /// <inheritdoc />
    /// <remarks>
    /// What is in the items is in their libraries too, except for the albums of an artist without a folder.
    /// </remarks>
    public ScanTargets GetTargets(ScanRequest request)
    {
        var itemIds = _storedItems.AddAlbums(request.ItemIds);
        return new ScanTargets(_libraries.GetIdsOfItems(itemIds), itemIds);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<Subtree> ReadAsync(ScanRun run, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(run);

        await Task.CompletedTask.ConfigureAwait(false);
        var libraries = _libraries.Get([]);
        var contexts = new Dictionary<(Guid LibraryId, string Path), ScanContext>();
        var (containers, items) = _storedItems.Read(_storedItems.AddDescendants(run.Request.ItemIds), GetContext);

        run.Progress.AddSearchedLibrary(containers.Count + items.Count);
        foreach (var libraryId in containers.Concat(items).Select(i => i.Context.Root.LibraryId).Distinct().ToList())
        {
            foreach (var subtree in Subtree.Create(
                libraryId,
                containers.Where(i => i.Context.Root.LibraryId.Equals(libraryId)).ToList(),
                items.Where(i => i.Context.Root.LibraryId.Equals(libraryId)).ToList(),
                new RemovedFiles()))
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return subtree;
            }
        }

        ScanContext GetContext(BaseItem item)
        {
            var root = FindRoot(item, libraries);
            if (!contexts.TryGetValue((root.LibraryId, root.Path), out var context))
            {
                context = run.CreateContext(root);
                contexts[(root.LibraryId, root.Path)] = context;
            }

            return context;
        }
    }

    private LibraryScanRoot FindRoot(BaseItem item, IReadOnlyList<ScanLibrary> libraries)
    {
        if (!string.IsNullOrEmpty(item.Path)
            && libraries.SelectMany(l => l.Roots).FirstOrDefault(r => _fileSystem.ContainsSubPath(r.Path, item.Path)) is { } root)
        {
            return root;
        }

        // Something without a folder, such as a season, or in no library at all, such as a person.
        var library = _libraryManager.GetCollectionFolders(item).FirstOrDefault();
        var libraryId = library?.Id ?? Guid.Empty;
        return libraries.Where(l => l.Id.Equals(libraryId)).SelectMany(l => l.Roots).FirstOrDefault()
            ?? new LibraryScanRoot
            {
                LibraryId = libraryId,
                Path = string.Empty,
                LibraryOptions = library is null ? new LibraryOptions() : _libraryManager.GetLibraryOptions(library)
            };
    }
}
