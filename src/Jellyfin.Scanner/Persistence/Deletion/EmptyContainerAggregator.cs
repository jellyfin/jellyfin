using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Persistence.Planning;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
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

    /// <summary>
    /// Initializes a new instance of the <see cref="EmptyContainerAggregator"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="itemRepository">The item repository.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="deletions">Plans deletions.</param>
    public EmptyContainerAggregator(ILibraryManager libraryManager, IItemRepository itemRepository, IFileSystem fileSystem, DeletionPlanner deletions)
    {
        _libraryManager = libraryManager;
        _itemRepository = itemRepository;
        _fileSystem = fileSystem;
        _deletions = deletions;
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
            foreach (var library in _libraryManager.GetVirtualFolders())
            {
                if (Guid.TryParse(library.ItemId, out var id) && (result.Request.LibraryIds.Count == 0 || result.Request.LibraryIds.Contains(id)))
                {
                    var roots = library.Locations.Where(IsReachable).ToList();
                    var containers = _itemRepository.GetEmptyFolders(id).Where(c => string.IsNullOrEmpty(c.Path) || roots.Exists(r => _fileSystem.ContainsSubPath(r, c.Path)));
                    operations.AddRange(PersistencePlanner.CreateDeletes(_deletions.PlanAbandoned(id, containers)));
                }
            }
        }

        return ValueTask.FromResult(operations.Count == 0
            ? null
            : new PersistencePlan { LibraryId = Guid.Empty, CorrelationId = result.Request.CorrelationId, Operations = operations });
    }

    // Like in Stage 1: the folder that a drive is mounted on can still be there without the drive, but then it is empty.
    private bool IsReachable(string path) => _fileSystem.DirectoryExists(path) && _fileSystem.GetFileSystemEntryPaths(path).Any();
}
