using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Identity;
using Jellyfin.Scanner.Persistence.Planning;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Persistence.Aggregation;

/// <summary>
/// Keeps the items that only exist because others name them, such as genres. New names get an item in the same transaction as
/// the items that use them. Items nobody names any more are deleted at the end of the scan.
/// </summary>
/// <typeparam name="T">The type of the items.</typeparam>
internal abstract class ByNameAggregator<T> : IScanAggregator
    where T : BaseItem, new()
{
    private readonly IItemIdGenerator _ids;

    // The names that changed and deleted items had, for each scan that is not about whole libraries. Stage 4 handles one subtree after
    // the other.
    private readonly ConditionalWeakTable<ScanRequest, HashSet<string>> _droppedNames = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="ByNameAggregator{T}"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager. Only used to read.</param>
    /// <param name="storedItems">The stored items.</param>
    /// <param name="ids">Knows the IDs that the server gives to names.</param>
    protected ByNameAggregator(ILibraryManager libraryManager, StoredItems storedItems, IItemIdGenerator ids)
    {
        _ids = ids;
        LibraryManager = libraryManager;
        StoredItems = storedItems;
    }

    /// <inheritdoc />
    public string Name => typeof(T).Name;

    /// <inheritdoc />
    public virtual int Order => 0;

    /// <summary>
    /// Gets the library manager.
    /// </summary>
    protected ILibraryManager LibraryManager { get; }

    /// <summary>
    /// Gets the stored items.
    /// </summary>
    protected StoredItems StoredItems { get; }

    /// <summary>
    /// Gets what the names stand for.
    /// </summary>
    protected abstract BaseItemKind Kind { get; }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PersistenceOperation>> AggregateSubtreeAsync(PersistencePlan plan, ScanRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(request);

        if (!IsOfLibraries(request))
        {
            _droppedNames.GetOrCreateValue(request).UnionWith(GetDroppedNames(plan.Operations));
        }

        var saves = plan.Operations.Where(o => o.Kind != PersistenceOperationKind.Delete).ToList();
        return ValueTask.FromResult<IReadOnlyList<PersistenceOperation>>(saves.Count == 0 ? [] : Aggregate(saves));
    }

    /// <inheritdoc />
    public ValueTask<PersistencePlan?> CompleteScanAsync(ScanResult result, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);

        // Only a complete scan tells that nobody uses a name.
        if (result.Status != ScanStatus.Completed)
        {
            return ValueTask.FromResult<PersistencePlan?>(null);
        }

        // To look for all unused names, everything on the server has to be read. That is too much for every file that the library
        // monitor finds, and only what the scan has changed can be unused now.
        IReadOnlyList<PersistenceOperation> missing = [];
        IReadOnlyList<BaseItem> unused;
        if (IsOfLibraries(result.Request))
        {
            var names = GetStoredNames();
            missing = CreateMissing(names);
            unused = GetDead(names);
        }
        else
        {
            unused = _droppedNames.TryGetValue(result.Request, out var names) ? GetUnused(names) : [];
        }

        var operations = missing
            .Concat(unused.Where(i => !i.IsLocked).Select(i => new PersistenceOperation { Kind = PersistenceOperationKind.Delete, ItemId = i.Id, Item = i }))
            .ToList();
        return ValueTask.FromResult(operations.Count == 0
            ? null
            : new PersistencePlan { LibraryId = Guid.Empty, CorrelationId = result.Request.CorrelationId, Operations = operations });
    }

    /// <summary>
    /// Gets the names an item uses.
    /// </summary>
    /// <param name="operation">The operation that saves the item.</param>
    /// <returns>The names.</returns>
    protected abstract IEnumerable<string> GetNames(PersistenceOperation operation);

    /// <summary>
    /// Gets the names that stored items use.
    /// </summary>
    /// <returns>The names.</returns>
    protected abstract IReadOnlyList<string> GetStoredNames();

    /// <summary>
    /// Gets the folder with the images and metadata of the item with a name.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <returns>The path.</returns>
    protected abstract string GetPath(string name);

    /// <summary>
    /// Gets the stored items that nobody uses any more.
    /// </summary>
    /// <param name="names">All names in use.</param>
    /// <returns>The items.</returns>
    protected abstract IReadOnlyList<BaseItem> GetDead(IReadOnlyList<string> names);

    /// <summary>
    /// Gets the names that items had before a plan and do not have after it.
    /// </summary>
    /// <param name="operations">The operations of the plan, which is not written yet.</param>
    /// <returns>The names. Other items can still have them.</returns>
    protected virtual IEnumerable<string> GetDroppedNames(IReadOnlyList<PersistenceOperation> operations)
        => operations.SelectMany(o => o switch
        {
            { Kind: PersistenceOperationKind.Delete } => GetNames(o),
            { Previous: { } previous } => GetNames(o with { Item = previous }).Except(GetNames(o)),
            _ => []
        });

    /// <summary>
    /// Gets the IDs of the items for some names.
    /// </summary>
    /// <param name="names">The names.</param>
    /// <returns>The IDs.</returns>
    protected virtual IEnumerable<Guid> GetIds(IReadOnlyCollection<string> names) => names.Select(GetId);

    /// <summary>
    /// Gets the ID of the item with a name. The server only finds the item by this one, so an item that has the same name but
    /// another ID does not count.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <returns>The ID.</returns>
    protected Guid GetId(string name) => _ids.GetNameId<T>(name);

    /// <summary>
    /// Gets the operations that follow from what is saved.
    /// </summary>
    /// <param name="saves">The operations that save items.</param>
    /// <returns>The operations to add.</returns>
    protected virtual IReadOnlyList<PersistenceOperation> Aggregate(IReadOnlyList<PersistenceOperation> saves) => CreateMissing(saves.SelectMany(GetNames));

    /// <summary>
    /// Creates the items for names that do not have one.
    /// </summary>
    /// <param name="names">The names.</param>
    /// <returns>The operations that insert them.</returns>
    protected virtual IReadOnlyList<PersistenceOperation> CreateMissing(IEnumerable<string> names)
    {
        // Different spellings can have the same ID.
        var byId = names
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.Ordinal)
            .Select(n => (Id: GetId(n), Name: n))
            .DistinctBy(n => n.Id)
            .ToDictionary(n => n.Id, n => n.Name);
        var existing = StoredItems.GetExistingIds(byId.Keys);
        return byId.Where(n => !existing.Contains(n.Key)).Select(n => CreateInsert(n.Key, n.Value)).ToList();
    }

    private static bool IsOfLibraries(ScanRequest request) => request.Mode is ScanMode.ScanAll or ScanMode.ScanChanged;

    private IReadOnlyList<BaseItem> GetUnused(HashSet<string> names)
        => names.Count == 0
            ? []
            : StoredItems.GetByIds(GetIds(names).Except(GetIds(StoredItems.GetUsedNames(Kind, names)))).Values.Where(i => i is T and not MusicArtist { IsAccessedByName: false }).ToList();

    private PersistenceOperation CreateInsert(Guid id, string name)
    {
        // It has no refresh date, which says that it still needs its metadata.
        var date = DateTime.UtcNow;
        var item = new T
        {
            Id = id,
            Name = name,
            Path = GetPath(name),
            DateCreated = date,
            DateModified = date,
            DateLastSaved = date
        };
        item.PresentationUniqueKey = item.CreatePresentationUniqueKey();
        return new PersistenceOperation { Kind = PersistenceOperationKind.Insert, ItemId = id, Item = item, UpdateReason = ItemUpdateType.MetadataImport };
    }
}
