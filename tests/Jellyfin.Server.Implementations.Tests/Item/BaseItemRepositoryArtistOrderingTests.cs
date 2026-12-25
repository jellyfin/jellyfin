using System;
using System.Linq;
using Emby.Server.Implementations.Data;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Server.Implementations.Item;
using MediaBrowser.Controller.Entities;
using Xunit;
using BaseItemKind = Jellyfin.Data.Enums.BaseItemKind;
using ItemSortBy = Jellyfin.Data.Enums.ItemSortBy;

namespace Jellyfin.Server.Implementations.Tests.Item;

/// <summary>
/// Sorting by artist or album artist has to use the artist's sort name, the same one the artist list
/// sorts by, so "The Beatles" sorts under B and not under T.
/// </summary>
public sealed class BaseItemRepositoryArtistOrderingTests : SqliteDbTestFixture
{
    private readonly ItemTypeLookup _itemTypeLookup = new();
    private readonly BaseItemRepository _repository;

    public BaseItemRepositoryArtistOrderingTests()
    {
        _repository = CreateBaseItemRepository(_itemTypeLookup);
    }

    [Fact]
    public void AlbumArtist_SortsByArtistSortName()
    {
        using (var context = CreateDbContext())
        {
            AddArtist(context, "The Cure", "cure");
            AddArtist(context, "Blondie", "blondie");
            AddArtist(context, "The Beatles", "beatles");

            AddItem(context, BaseItemKind.MusicAlbum, "Disintegration", ItemValueType.AlbumArtist, "The Cure");
            AddItem(context, BaseItemKind.MusicAlbum, "Parallel Lines", ItemValueType.AlbumArtist, "Blondie");
            AddItem(context, BaseItemKind.MusicAlbum, "Abbey Road", ItemValueType.AlbumArtist, "The Beatles");
            context.SaveChanges();
        }

        Assert.Equal(["Abbey Road", "Parallel Lines", "Disintegration"], GetNames(BaseItemKind.MusicAlbum, ItemSortBy.AlbumArtist));
    }

    [Fact]
    public void Artist_SortsByArtistSortName()
    {
        using (var context = CreateDbContext())
        {
            AddArtist(context, "The Cure", "cure");
            AddArtist(context, "Talking Heads", "talking heads");

            AddItem(context, BaseItemKind.Audio, "Lovesong", ItemValueType.Artist, "The Cure");
            AddItem(context, BaseItemKind.Audio, "Psycho Killer", ItemValueType.Artist, "Talking Heads");
            context.SaveChanges();
        }

        Assert.Equal(["Lovesong", "Psycho Killer"], GetNames(BaseItemKind.Audio, ItemSortBy.Artist));
    }

    [Fact]
    public void AlbumArtist_WithoutArtistItem_SortsByCreditedName()
    {
        using (var context = CreateDbContext())
        {
            AddArtist(context, "Blondie", "blondie");

            // No MusicArtist row exists for this credit yet.
            AddItem(context, BaseItemKind.MusicAlbum, "Adventure", ItemValueType.AlbumArtist, "Zebra");
            AddItem(context, BaseItemKind.MusicAlbum, "Parallel Lines", ItemValueType.AlbumArtist, "Blondie");
            context.SaveChanges();
        }

        Assert.Equal(["Parallel Lines", "Adventure"], GetNames(BaseItemKind.MusicAlbum, ItemSortBy.AlbumArtist));
    }

    private string[] GetNames(BaseItemKind kind, ItemSortBy sortBy)
    {
        return _repository
            .GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = [kind],
                OrderBy = [(sortBy, SortOrder.Ascending)]
            })
            .Select(i => i.Name)
            .ToArray();
    }

    private void AddArtist(JellyfinDbContext context, string name, string sortName)
    {
        var id = Guid.NewGuid();
        context.BaseItems.Add(new BaseItemEntity
        {
            Id = id,
            Type = _itemTypeLookup.BaseItemKindNames[BaseItemKind.MusicArtist],
            Name = name,
            CleanName = name.ToLowerInvariant(),
            SortName = sortName,
            PresentationUniqueKey = id.ToString("N"),
            IsFolder = true,
            IsVirtualItem = false
        });
    }

    private void AddItem(JellyfinDbContext context, BaseItemKind kind, string name, ItemValueType artistType, string artist)
    {
        var id = Guid.NewGuid();
        var item = new BaseItemEntity
        {
            Id = id,
            Type = _itemTypeLookup.BaseItemKindNames[kind],
            Name = name,
            CleanName = name.ToLowerInvariant(),
            SortName = name.ToLowerInvariant(),
            PresentationUniqueKey = id.ToString("N"),
            IsFolder = kind == BaseItemKind.MusicAlbum,
            IsVirtualItem = false
        };
        context.BaseItems.Add(item);

        var itemValue = new ItemValue
        {
            ItemValueId = Guid.NewGuid(),
            Type = artistType,
            Value = artist,
            CleanValue = artist.ToLowerInvariant()
        };
        context.ItemValues.Add(itemValue);
        context.ItemValuesMap.Add(new ItemValueMap
        {
            ItemId = id,
            ItemValueId = itemValue.ItemValueId,
            Item = item,
            ItemValue = itemValue
        });
    }
}
