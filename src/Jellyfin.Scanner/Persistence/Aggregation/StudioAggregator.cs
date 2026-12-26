using System;
using System.Collections.Generic;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Identity;
using Jellyfin.Scanner.Persistence.Planning;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Persistence.Aggregation;

/// <summary>
/// Keeps the studios.
/// </summary>
internal sealed class StudioAggregator : ByNameAggregator<Studio>
{
    private readonly IItemRepository _itemRepository;

    /// <summary>
    /// Initializes a new instance of the <see cref="StudioAggregator"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="storedItems">The stored items.</param>
    /// <param name="ids">Knows the IDs that the server gives to names.</param>
    /// <param name="itemRepository">The item repository.</param>
    public StudioAggregator(ILibraryManager libraryManager, StoredItems storedItems, IItemIdGenerator ids, IItemRepository itemRepository)
        : base(libraryManager, storedItems, ids)
    {
        _itemRepository = itemRepository;
    }

    /// <inheritdoc />
    protected override BaseItemKind Kind => BaseItemKind.Studio;

    /// <inheritdoc />
    protected override IEnumerable<string> GetNames(PersistenceOperation operation) => operation.Item!.Studios;

    /// <inheritdoc />
    protected override IReadOnlyList<string> GetStoredNames() => _itemRepository.GetStudioNames();

    /// <inheritdoc />
    protected override string GetPath(string name) => Studio.GetPath(name);

    /// <inheritdoc />
    protected override IReadOnlyList<BaseItem> GetDead(IReadOnlyList<string> names)
        => LibraryManager.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.Studio], IsDeadStudio = true, IsLocked = false });
}
