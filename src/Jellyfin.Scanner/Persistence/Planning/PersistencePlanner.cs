using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.FileScan;
using Jellyfin.Scanner.Identity;
using Jellyfin.Scanner.Persistence.Deletion;
using Jellyfin.Scanner.Persistence.UserData;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.Persistence.Planning;

/// <summary>
/// Stage 4: compares a subtree with what is stored and lists the writes that make up the difference.
/// </summary>
internal sealed class PersistencePlanner : IPersistencePlanner
{
    private readonly ILibraryManager _libraryManager;
    private readonly IFileSystem _fileSystem;
    private readonly StoredItems _storedItems;
    private readonly IItemIdGenerator _ids;
    private readonly MoveMatcher _moves;
    private readonly ContainerMatcher _containers;
    private readonly ReferenceUpdater _references;
    private readonly VersionPlanner _versions;
    private readonly DeletionPlanner _deletions;
    private readonly NewestMediaUpdater _newestMedia;
    private readonly UserDataHeirFinder _heirs;

    /// <summary>
    /// Initializes a new instance of the <see cref="PersistencePlanner"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="storedItems">The stored items.</param>
    /// <param name="ids">Creates the IDs of new items.</param>
    /// <param name="moves">Matches moved files.</param>
    /// <param name="containers">Matches containers.</param>
    /// <param name="references">Updates references between items.</param>
    /// <param name="versions">Plans versions and parts.</param>
    /// <param name="deletions">Plans deletions.</param>
    /// <param name="newestMedia">Updates the date of the newest episode.</param>
    /// <param name="heirs">Finds what gets the user data of deleted items.</param>
    public PersistencePlanner(
        ILibraryManager libraryManager,
        IFileSystem fileSystem,
        StoredItems storedItems,
        IItemIdGenerator ids,
        MoveMatcher moves,
        ContainerMatcher containers,
        ReferenceUpdater references,
        VersionPlanner versions,
        DeletionPlanner deletions,
        NewestMediaUpdater newestMedia,
        UserDataHeirFinder heirs)
    {
        _libraryManager = libraryManager;
        _fileSystem = fileSystem;
        _storedItems = storedItems;
        _ids = ids;
        _moves = moves;
        _containers = containers;
        _references = references;
        _versions = versions;
        _deletions = deletions;
        _newestMedia = newestMedia;
        _heirs = heirs;
    }

    /// <inheritdoc />
    public ValueTask<PersistencePlan> CreatePlanAsync(PersistenceInput input, ScanRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(request);

        var state = new PlanState(input);
        _versions.AddItems(state);
        LoadStored(state, request.Mode is ScanMode.EnrichMetadata or ScanMode.EnrichImages);
        RepeatContentOfReidentifiedContainers(state);
        cancellationToken.ThrowIfCancellationRequested();

        _moves.Match(state);
        KeepMovableFiles(state);
        _containers.Match(state);
        AvoidUsedIds(state);
        cancellationToken.ThrowIfCancellationRequested();

        _references.Update(state);
        _versions.Update(state);
        _deletions.Plan(state);
        _newestMedia.Update(state, request.Mode == ScanMode.ScanAll);

        var operations = CreateOperations(state);
        var outdatedIds = state.Items.Where(i => i.NeedsRepeat).Select(i => i.Id).ToList();
        return ValueTask.FromResult(new PersistencePlan
        {
            LibraryId = input.LibraryId,
            CorrelationId = request.CorrelationId,
            SubtreeRoot = input.SubtreeRoot,
            Operations = operations,
            UserDataHeirs = _heirs.Find(state),
            CheckedItems = input.Containers.Concat(input.Items)
                .Where(i => i.Source.ExistingItemId is not null && i.Item.DateLastRefreshed >= input.StartedUtc)
                .Select(i => i.Source.ExistingItemId!.Value)
                .Except(outdatedIds)
                .ToList(),
            CheckedUtc = input.StartedUtc.GetValueOrDefault(),
            OutdatedItems = outdatedIds,
            FollowUpJobs = FollowUpJobs.Create(operations, GetLibraryOptions(input.LibraryId), request)
        });
    }

    /// <summary>
    /// Creates the operations for everything that is to be deleted. What is in an item comes before the item.
    /// </summary>
    /// <param name="state">The state of the plan.</param>
    /// <returns>The operations.</returns>
    public static IEnumerable<PersistenceOperation> CreateDeletes(PlanState state)
        => state.Deleted
            .OrderBy(i => i.IsFolder ? 2 : i.OwnerId.Equals(Guid.Empty) ? 1 : 0)
            .Select(i => new PersistenceOperation
            {
                Kind = PersistenceOperationKind.Delete,
                ItemId = i.Id,
                Item = i,
                ParentId = i.ParentId.Equals(Guid.Empty) ? null : i.ParentId,
                ReplacementId = state.GetReplacement(i.Id)?.Id
            });

    private List<PersistenceOperation> CreateOperations(PlanState state)
    {
        var date = DateTime.UtcNow;
        var folders = GetLibraryFolders();
        var saves = state.Items
            .Where(i => i.IsWritten && (i.Stored is null || ChangeComparer.HasChanged(i)))
            .OrderBy(GetLevel)
            .Select(i =>
            {
                i.Item.DateLastSaved = date;
                return CreateSave(i, GetLibraryIds(i, folders, state.Input.LibraryId));
            });
        return saves.Concat(CreateDeletes(state)).ToList();
    }

    // Containers are in the right order already.
    private static int GetLevel(PlanItem item) =>
        item.Container is not null ? 0 :
        item.Primary is not null ? 2 :
        item.Item.ExtraType is not null ? 3 :
        item.Item.IsFolder ? 0 :
        1;

    private static PersistenceOperation CreateSave(PlanItem item, IReadOnlyList<Guid> libraryIds)
    {
        var reason = (item.Source?.UpdateType ?? ItemUpdateType.None) & ~ItemUpdateType.None;
        return new PersistenceOperation
        {
            Kind = item.Stored is null ? PersistenceOperationKind.Insert : item.HasMoved ? PersistenceOperationKind.Move : PersistenceOperationKind.Update,
            ItemId = item.Id,
            Item = item.Item,
            Previous = item.Stored,
            Source = item.IsOutdated ? null : item.Source is null || ReferenceEquals(item.Source.Item, item.Item) ? item.Source : item.Source with { Item = item.Item },
            ParentId = item.Item.ParentId.Equals(Guid.Empty) ? null : item.Item.ParentId,
            LibraryIds = libraryIds,
            PreviousPath = item.HasMoved ? item.StoredPath : null,
            ReplacementId = item.Replacement?.Id,
            UpdateReason = reason == 0 ? ItemUpdateType.MetadataImport : reason
        };
    }

    // Those that were not moved here can still turn up in another subtree.
    private static void KeepMovableFiles(PlanState state)
    {
        foreach (var id in state.Input.MovableFiles.Select(f => f.KnownItemId).OfType<Guid>())
        {
            state.Removed.Remove(id);
        }
    }

    private LibraryOptions GetLibraryOptions(Guid libraryId)
        => !libraryId.Equals(Guid.Empty) && _libraryManager.GetItemById(libraryId) is { } library ? _libraryManager.GetLibraryOptions(library) : new LibraryOptions();

    // What is in a folder inside that of another library only belongs to the other one, which shows it to both.
    private List<(Guid LibraryId, string Path)> GetLibraryFolders()
    {
        var folders = _libraryManager.GetUserRootFolder().Children.OfType<ICollectionFolder>().SelectMany(l => l.PhysicalLocations.Select(p => (LibraryId: l.Id, Path: p))).ToList();
        return folders.FindAll(f => !SharedFolders.IsInOther(f.Path, folders.Select(o => o.Path), _fileSystem));
    }

    // This has to be asked for each item. Libraries can have the same folder, and a plan can change an item of another library, such as a
    // version that a user has linked. When a library is removed, everything that is said to be in it is deleted.
    private List<Guid> GetLibraryIds(PlanItem item, IReadOnlyList<(Guid LibraryId, string Path)> folders, Guid scannedId)
    {
        var path = item.Item.Path;
        var ids = folders
            .Where(f => !string.IsNullOrEmpty(path) && _fileSystem.ContainsSubPath(f.Path, path))
            .Select(f => f.LibraryId);

        // People, genres and the like are in no library.
        return (item.Source is null || scannedId.Equals(Guid.Empty) ? ids : ids.Append(scannedId)).Distinct().ToList();
    }

    // Whoever identifies a series again changes what its episodes are. Those that Stage 3 looked up with the old one are wrong.
    private static void RepeatContentOfReidentifiedContainers(PlanState state)
    {
        var ids = state.Items.Where(i => i.IsReidentified && i.Container is not null).Select(i => i.Id).ToHashSet();
        if (ids.Count == 0)
        {
            return;
        }

        foreach (var item in state.Items.Where(i => i is { IsOutdated: false, Source.MetadataChanged: true }
            && i.Source.Source.Containers.Any(c => c.ExistingItemId is { } id && ids.Contains(id))))
        {
            item.Repeat();
        }
    }

    private void LoadStored(PlanState state, bool isRefresh)
    {
        var removedIds = state.Input.IsLibraryRootReachable
            ? state.Input.RemovedFiles.Concat(state.Input.MovableFiles).Select(f => f.KnownItemId).OfType<Guid>().ToHashSet()
            : [];
        var byId = _storedItems.GetByIds(state.Items.Select(i => i.Source?.Source.ExistingItemId).OfType<Guid>().Concat(removedIds));
        foreach (var removed in removedIds.Where(byId.ContainsKey).Select(id => byId[id]).Where(i => i.CanDelete()))
        {
            state.Removed[removed.Id] = removed;
        }

        // A scan can delete an item while it is refreshed. Only a scan adds items.
        foreach (var item in state.Items.Where(i => isRefresh && FindById(i.Primary ?? i) is null))
        {
            item.IsDropped = true;
        }

        var byPath = _storedItems.GetByPaths(state.Items.Where(i => i.IsWritten && FindById(i) is null).Select(i => i.Item.Path));
        foreach (var item in state.Items.Where(i => i.IsWritten))
        {
            var stored = FindById(item) is { } known ? [known] : string.IsNullOrEmpty(item.Item.Path) ? [] : byPath[item.Item.Path].ToList();
            if (stored.Find(i => i.GetType() == item.Item.GetType() && state.FindStored(i.Id) is null) is { } same)
            {
                state.SetStored(item, same);
                item.KeepNewerItem(same);
            }
            else if (item.Container is null)
            {
                foreach (var other in stored.Where(i => !i.IsFolder && state.FindStored(i.Id) is null))
                {
                    Replace(state, item, other);
                }
            }
        }

        BaseItem? FindById(PlanItem item) => item.Source?.Source.ExistingItemId is { } id ? byId.GetValueOrDefault(id) : null;
    }

    // The file is something else than before. The type of an item cannot change, so this is another item.
    private void Replace(PlanState state, PlanItem item, BaseItem stored)
    {
        if (item.Id.Equals(stored.Id))
        {
            item.SetNewId(_ids.Create(item.Item.Path, item.Item.GetType(), id => id.Equals(stored.Id)));
        }

        item.Item.DateCreated = stored.DateCreated;
        state.Removed.Remove(stored.Id);
        state.Delete(stored, item.Primary ?? item);
    }

    // Stage 2.5 only knows the IDs in its own library, and not those of the versions that were added since.
    private void AvoidUsedIds(PlanState state)
    {
        var used = _storedItems.GetByIds(state.Items.Where(i => i.IsNew).Select(i => i.Id));
        foreach (var item in state.Items.Where(i => i.IsNew && used.ContainsKey(i.Id)))
        {
            item.SetNewId(_ids.Create());
        }
    }
}
