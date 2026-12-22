using System;
using System.Collections.Generic;
using Jellyfin.Scanner.Aggregation.Stored;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Persistence;

/// <summary>
/// Reads where the items of a library are from the item repository.
/// </summary>
internal sealed class KnownItemIndex : IKnownItemIndex
{
    private readonly IItemRepository _itemRepository;

    /// <summary>
    /// Initializes a new instance of the <see cref="KnownItemIndex"/> class.
    /// </summary>
    /// <param name="itemRepository">The item repository.</param>
    public KnownItemIndex(IItemRepository itemRepository)
    {
        _itemRepository = itemRepository;
    }

    /// <inheritdoc />
    public IReadOnlyList<KnownItem> GetFolders(Guid libraryId) => _itemRepository.GetKnownFolderItems(libraryId);

    /// <inheritdoc />
    public IReadOnlyList<KnownItem> GetFiles(Guid libraryId, FolderScope? scope) => _itemRepository.GetKnownFileItems(libraryId, scope);

    /// <inheritdoc />
    public IReadOnlyList<KnownItem> GetOwned(IReadOnlyCollection<Guid> ownerIds) => _itemRepository.GetKnownOwnedItems(ownerIds);
}
