using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Identity;
using Jellyfin.Scanner.Persistence.Planning;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Persistence.Aggregation;

/// <summary>
/// Keeps the genres of music.
/// </summary>
internal sealed class MusicGenreAggregator : ByNameAggregator<MusicGenre>
{
    private readonly IItemRepository _itemRepository;
    private readonly IItemTypeLookup _itemTypes;

    /// <summary>
    /// Initializes a new instance of the <see cref="MusicGenreAggregator"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="storedItems">The stored items.</param>
    /// <param name="ids">Knows the IDs that the server gives to names.</param>
    /// <param name="itemRepository">The item repository.</param>
    /// <param name="itemTypes">Tells which items are music.</param>
    public MusicGenreAggregator(ILibraryManager libraryManager, StoredItems storedItems, IItemIdGenerator ids, IItemRepository itemRepository, IItemTypeLookup itemTypes)
        : base(libraryManager, storedItems, ids)
    {
        _itemRepository = itemRepository;
        _itemTypes = itemTypes;
    }

    /// <inheritdoc />
    protected override BaseItemKind Kind => BaseItemKind.MusicGenre;

    /// <inheritdoc />
    protected override IEnumerable<string> GetNames(PersistenceOperation operation)
        => _itemTypes.MusicGenreTypes.Contains(operation.Item!.GetType().FullName) ? operation.Item.Genres : [];

    /// <inheritdoc />
    protected override IReadOnlyList<string> GetStoredNames() => _itemRepository.GetMusicGenreNames();

    /// <inheritdoc />
    protected override string GetPath(string name) => MusicGenre.GetPath(name);

    /// <inheritdoc />
    protected override IReadOnlyList<BaseItem> GetDead(IReadOnlyList<string> names)
        => LibraryManager.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.MusicGenre], IsDeadGenre = true, IsLocked = false });
}
