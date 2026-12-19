using System;
using System.Collections.Generic;
using Jellyfin.Data.Enums;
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
    /// <param name="itemRepository">The item repository.</param>
    public StudioAggregator(ILibraryManager libraryManager, StoredItems storedItems, IItemRepository itemRepository)
        : base(libraryManager, storedItems)
    {
        _itemRepository = itemRepository;
    }

    /// <inheritdoc />
    protected override IEnumerable<string> GetNames(PersistenceOperation operation) => operation.Item!.Studios;

    /// <inheritdoc />
    protected override IReadOnlyList<string> GetStoredNames() => _itemRepository.GetStudioNames();

    /// <inheritdoc />
    protected override Guid GetId(string name) => LibraryManager.GetStudioId(name);

    /// <inheritdoc />
    protected override string GetPath(string name) => Studio.GetPath(name);

    /// <inheritdoc />
    protected override IReadOnlyList<BaseItem> GetDead(IReadOnlyList<string> names)
        => LibraryManager.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.Studio], IsDeadStudio = true, IsLocked = false });
}
