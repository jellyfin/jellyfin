using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.FileScan;
using Jellyfin.Scanner.Identity;
using Jellyfin.Scanner.Persistence.Planning;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.Persistence.Deletion;

/// <summary>
/// Deletes containers that stayed without items because there was still something in their folder, once that is gone too.
/// No file of the library tells about it, so it has to be looked for.
/// </summary>
internal sealed class EmptyContainerAggregator : IScanAggregator
{
    private readonly ILibraryManager _libraryManager;
    private readonly IItemRepository _itemRepository;
    private readonly IFileSystem _fileSystem;
    private readonly DeletionPlanner _deletions;
    private readonly IFileComparer _files;

    /// <summary>
    /// Initializes a new instance of the <see cref="EmptyContainerAggregator"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="itemRepository">The item repository.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="deletions">Plans deletions.</param>
    /// <param name="files">Tells which library folders can be read.</param>
    public EmptyContainerAggregator(
        ILibraryManager libraryManager,
        IItemRepository itemRepository,
        IFileSystem fileSystem,
        DeletionPlanner deletions,
        IFileComparer files)
    {
        _libraryManager = libraryManager;
        _itemRepository = itemRepository;
        _fileSystem = fileSystem;
        _deletions = deletions;
        _files = files;
    }

    /// <inheritdoc />
    public string Name => "Empty containers";

    /// <inheritdoc />
    public int Order => -10;

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PersistenceOperation>> AggregateSubtreeAsync(PersistencePlan plan, ScanRequest request, CancellationToken cancellationToken)
        => ValueTask.FromResult<IReadOnlyList<PersistenceOperation>>([]);

    /// <inheritdoc />
    public ValueTask<PersistencePlan?> CompleteScanAsync(ScanResult result, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);

        var operations = new List<PersistenceOperation>();
        if (result.Status == ScanStatus.Completed)
        {
            // Like in Stage 1: the folder that a drive is mounted on can still be there without the drive, but then it is empty.
            var directoryService = new DirectoryService(_fileSystem);
            var libraries = _libraryManager.GetVirtualFolders().Where(l => Guid.TryParse(l.ItemId, out _)).Select(l => (Id: Guid.Parse(l.ItemId), l.Locations)).ToList();
            var scannedIds = SharedFolders.AddThoseWithTheFolders(result.Request.LibraryIds, libraries.SelectMany(l => l.Locations.Select(p => (l.Id, p))).ToList(), _fileSystem);
            foreach (var (id, locations) in libraries)
            {
                if (result.Request.LibraryIds.Count == 0 || scannedIds.Contains(id))
                {
                    var roots = locations.Where(l => _files.IsRootAccessible(l, directoryService)).ToList();
                    var containers = _itemRepository.GetEmptyFolders(id).Where(c => string.IsNullOrEmpty(c.Path) || roots.Exists(r => _fileSystem.ContainsSubPath(r, c.Path)));
                    operations.AddRange(PersistencePlanner.CreateDeletes(_deletions.PlanAbandoned(id, containers)));
                }
            }
        }

        return ValueTask.FromResult(operations.Count == 0
            ? null
            : new PersistencePlan { LibraryId = Guid.Empty, CorrelationId = result.Request.CorrelationId, Operations = operations });
    }
}
