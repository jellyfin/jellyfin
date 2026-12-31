using System;
using System.Linq;
using Emby.Server.Implementations.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Server.Implementations.Item;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using Xunit;
using BaseItemKind = Jellyfin.Data.Enums.BaseItemKind;

namespace Jellyfin.Server.Implementations.Tests.Item;

public sealed class BaseItemRepositoryAlbumIdsTests : SqliteDbTestFixture
{
    private readonly BaseItemRepository _repository;
    private readonly ItemTypeLookup _itemTypeLookup;
    private readonly Guid _albumId = Guid.NewGuid();
    private readonly Guid _otherAlbumId = Guid.NewGuid();

    public BaseItemRepositoryAlbumIdsTests()
    {
        _itemTypeLookup = new ItemTypeLookup();
        _repository = CreateBaseItemRepository(_itemTypeLookup);

        using var ctx = CreateDbContext();
        ctx.BaseItems.Add(Create(_albumId, BaseItemKind.MusicAlbum, "Album"));
        ctx.BaseItems.Add(Create(_otherAlbumId, BaseItemKind.MusicAlbum, "Other Album"));
        ctx.BaseItems.Add(Create(Guid.NewGuid(), BaseItemKind.Audio, "Track", parentId: _albumId, album: "Album"));
        ctx.BaseItems.Add(Create(Guid.NewGuid(), BaseItemKind.Audio, "Elsewhere", parentId: _otherAlbumId, album: "Album"));
        ctx.BaseItems.Add(Create(Guid.NewGuid(), BaseItemKind.MusicVideo, "Video", album: "Album"));
        ctx.BaseItems.Add(Create(Guid.NewGuid(), BaseItemKind.MusicVideo, "Unrelated Video", album: "Another Album"));
        ctx.SaveChanges();
    }

    [Fact]
    public void GetItemList_AlbumIds_ReturnsTracksOfTheAlbumByParent()
    {
        var result = _repository.GetItemList(Query(BaseItemKind.Audio));

        Assert.Equal(["Track"], result.Select(i => i.Name));
    }

    [Fact]
    public void GetItemList_AlbumIds_ReturnsMusicVideosWithMatchingAlbumName()
    {
        var result = _repository.GetItemList(Query(BaseItemKind.MusicVideo));

        Assert.Equal(["Video"], result.Select(i => i.Name));
    }

    private InternalItemsQuery Query(BaseItemKind type) => new()
    {
        DtoOptions = new DtoOptions(false),
        IncludeItemTypes = [type],
        AlbumIds = [_albumId]
    };

    private BaseItemEntity Create(Guid id, BaseItemKind kind, string name, Guid? parentId = null, string? album = null) => new()
    {
        Id = id,
        Type = _itemTypeLookup.BaseItemKindNames[kind],
        Name = name,
        CleanName = name.ToLowerInvariant(),
        PresentationUniqueKey = id.ToString("N"),
        ParentId = parentId,
        Album = album,
        IsFolder = kind == BaseItemKind.MusicAlbum,
        IsVirtualItem = false
    };
}
