using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Identity;
using Jellyfin.Scanner.Persistence.Planning;
using MediaBrowser.Controller.Entities;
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

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PersistenceOperation>> AggregateSubtreeAsync(PersistencePlan plan, ScanRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);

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

        var names = GetStoredNames();
        var operations = CreateMissing(names)
            .Concat(GetDead(names).Where(i => !i.IsLocked).Select(i => new PersistenceOperation { Kind = PersistenceOperationKind.Delete, ItemId = i.Id, Item = i }))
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
