using System;
using System.Collections.Generic;
using System.Linq;
using Emby.Server.Implementations.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Server.Implementations.Item;
using MediaBrowser.Controller.Entities;
using Xunit;
using LinkedChildType = Jellyfin.Database.Implementations.Entities.LinkedChildType;

namespace Jellyfin.Server.Implementations.Tests.Item;

/// <summary>
/// Covers which items are replaced by the box sets holding them when a query groups items into collections.
/// </summary>
public sealed class BaseItemRepositoryBoxSetCollapsingTests : SqliteDbTestFixture
{
    private readonly ItemTypeLookup _itemTypeLookup = new();
    private readonly BaseItemRepository _repository;
    private readonly Guid _movie;
    private readonly Guid _movieInBoxSet;
    private readonly Guid _movieInPlaylist;
    private readonly Guid _series;
    private readonly Guid _seriesInBoxSet;
    private readonly Guid _boxSet;
    private readonly Guid _seriesBoxSet;

    public BaseItemRepositoryBoxSetCollapsingTests()
    {
        _repository = CreateBaseItemRepository(_itemTypeLookup);

        _movie = AddItem(BaseItemKind.Movie);
        _movieInBoxSet = AddItem(BaseItemKind.Movie);
        _movieInPlaylist = AddItem(BaseItemKind.Movie);
        _series = AddItem(BaseItemKind.Series);
        _seriesInBoxSet = AddItem(BaseItemKind.Series);
        _boxSet = AddItem(BaseItemKind.BoxSet, _movieInBoxSet);
        _seriesBoxSet = AddItem(BaseItemKind.BoxSet, _seriesInBoxSet);
        AddItem(BaseItemKind.BoxSet);
        AddItem(BaseItemKind.Playlist, _movieInPlaylist);
    }

    [Fact]
    public void AllTypes_ReplacesEveryLinkedItemWithItsBoxSet()
    {
        Assert.Equal(new[] { _movie, _movieInPlaylist, _series, _boxSet, _seriesBoxSet }.ToHashSet(), GetCollapsed([]));
    }

    [Fact]
    public void MoviesOnly_KeepsSeriesInBoxSets()
    {
        Assert.Equal(new[] { _movie, _movieInPlaylist, _series, _seriesInBoxSet, _boxSet }.ToHashSet(), GetCollapsed([BaseItemKind.Movie]));
    }

    [Theory]
    [InlineData]
    [InlineData(BaseItemKind.Movie)]
    public void BoxSetOfFilteredOutItems_IsNotReturned(params BaseItemKind[] collapsibleTypes)
    {
        Assert.Equal(new[] { _movie, _movieInPlaylist, _series }.ToHashSet(), GetCollapsed(collapsibleTypes, _movieInBoxSet, _seriesInBoxSet));
    }

    private HashSet<Guid> GetCollapsed(BaseItemKind[] collapsibleTypes, params Guid[] excludeItemIds)
        => _repository.GetItemIdsList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Series],
            ExcludeItemIds = excludeItemIds,
            CollapseBoxSetItems = true,
            CollapseBoxSetItemTypes = collapsibleTypes
        }).ToHashSet();

    private Guid AddItem(BaseItemKind kind, params Guid[] linkedChildren)
    {
        using var context = CreateDbContext();
        var id = Guid.NewGuid();
        context.BaseItems.Add(new BaseItemEntity
        {
            Id = id,
            Type = _itemTypeLookup.BaseItemKindNames[kind],
            PresentationUniqueKey = id.ToString("N")
        });
        context.LinkedChildren.AddRange(linkedChildren.Select(childId => new LinkedChildEntity
        {
            ParentId = id,
            ChildId = childId,
            ChildType = LinkedChildType.Manual
        }));
        context.SaveChanges();

        return id;
    }
}
