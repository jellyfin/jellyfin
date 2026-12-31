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
/// Keeps the artists that tracks name. An artist with a folder does not need another item.
/// </summary>
internal sealed class ArtistAggregator : ByNameAggregator<MusicArtist>
{
    private readonly IItemRepository _itemRepository;

    /// <summary>
    /// Initializes a new instance of the <see cref="ArtistAggregator"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="storedItems">The stored items.</param>
    /// <param name="ids">Knows the IDs that the server gives to names.</param>
    /// <param name="itemRepository">The item repository.</param>
    public ArtistAggregator(ILibraryManager libraryManager, StoredItems storedItems, IItemIdGenerator ids, IItemRepository itemRepository)
        : base(libraryManager, storedItems, ids)
    {
        _itemRepository = itemRepository;
    }

    /// <inheritdoc />
    protected override BaseItemKind Kind => BaseItemKind.MusicArtist;

    /// <inheritdoc />
    protected override IEnumerable<string> GetNames(PersistenceOperation operation)
        => ((operation.Item as IHasArtist)?.Artists ?? []).Concat((operation.Item as IHasAlbumArtist)?.AlbumArtists ?? []);

    /// <inheritdoc />
    protected override IReadOnlyList<string> GetStoredNames() => _itemRepository.GetAllArtistNames();

    /// <inheritdoc />
    protected override string GetPath(string name) => MusicArtist.GetPath(name);

    /// <inheritdoc />
    protected override IReadOnlyList<PersistenceOperation> Aggregate(IReadOnlyList<PersistenceOperation> saves)
    {
        var folders = saves.Select(o => o.Item).OfType<MusicArtist>().Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return CreateMissing(saves.SelectMany(GetNames).Where(n => !folders.Contains(n)));
    }

    /// <inheritdoc />
    protected override IReadOnlyList<PersistenceOperation> CreateMissing(IEnumerable<string> names)
    {
        var distinctNames = GetDistinct(names);
        var existing = GetExisting(distinctNames);
        return base.CreateMissing(distinctNames.Where(n => !existing.ContainsKey(n)));
    }

    /// <inheritdoc />
    protected override IReadOnlyList<BaseItem> GetDead(IReadOnlyList<string> names)
    {
        var usedIds = GetIds(names).ToHashSet();
        return LibraryManager
            .GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.MusicArtist], IsLocked = false })
            .OfType<MusicArtist>()
            .Where(a => a.IsAccessedByName && !usedIds.Contains(a.Id))
            .ToList();
    }

    /// <inheritdoc />
    protected override IEnumerable<Guid> GetIds(IReadOnlyCollection<string> names)
    {
        var distinctNames = GetDistinct(names);
        var existing = GetExisting(distinctNames);
        return distinctNames.Select(n => existing.TryGetValue(n, out var id) ? id : GetId(n));
    }

    private static List<string> GetDistinct(IEnumerable<string> names)
        => names.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private Dictionary<string, Guid> GetExisting(IReadOnlyList<string> names)
        => names.Count == 0
            ? []
            : LibraryManager.GetArtists(names)
                .Where(a => a.Value.Length > 0)
                .ToDictionary(a => a.Key, a => a.Value.OrderBy(i => i.IsAccessedByName).First().Id, StringComparer.OrdinalIgnoreCase);
}
