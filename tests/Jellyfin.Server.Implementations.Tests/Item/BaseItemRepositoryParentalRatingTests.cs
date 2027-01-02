using System;
using Emby.Server.Implementations.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Server.Implementations.Item;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Item;

/// <summary>
/// Covers the parental rating filters, including how requiring a rating interacts with the
/// account's block-unrated rule and the maximum allowed rating.
/// </summary>
public sealed class BaseItemRepositoryParentalRatingTests : SqliteDbTestFixture
{
    private const string MovieType = "MediaBrowser.Controller.Entities.Movies.Movie";

    private readonly BaseItemRepository _repository;

    private readonly Guid _withinLimit = Guid.NewGuid();
    private readonly Guid _aboveLimit = Guid.NewGuid();
    private readonly Guid _unrated = Guid.NewGuid();

    public BaseItemRepositoryParentalRatingTests()
    {
        using (var ctx = CreateDbContext())
        {
            Seed(ctx);
        }

        _repository = CreateBaseItemRepository(new ItemTypeLookup());
    }

    [Fact]
    public void HasParentalRating_WithBlockUnratedAndMax_ExcludesUnratedAndAboveLimit()
    {
        var ids = _repository.GetItemIdsList(new InternalItemsQuery
        {
            HasParentalRating = true,
            BlockUnratedItems = [UnratedItem.Movie],
            MaxParentalRating = new ParentalRatingScore(13, null)
        });

        Assert.Contains(_withinLimit, ids);
        Assert.DoesNotContain(_aboveLimit, ids);
        Assert.DoesNotContain(_unrated, ids);
    }

    [Fact]
    public void HasParentalRating_WithoutBlockUnratedOrMax_ExcludesOnlyUnrated()
    {
        var ids = _repository.GetItemIdsList(new InternalItemsQuery
        {
            HasParentalRating = true
        });

        Assert.Contains(_withinLimit, ids);
        Assert.Contains(_aboveLimit, ids);
        Assert.DoesNotContain(_unrated, ids);
    }

    [Fact]
    public void BlockUnrated_WithoutHasParentalRating_ExcludesUnratedAndKeepsRated()
    {
        var ids = _repository.GetItemIdsList(new InternalItemsQuery
        {
            HasParentalRating = null,
            BlockUnratedItems = [UnratedItem.Movie]
        });

        Assert.Contains(_withinLimit, ids);
        Assert.Contains(_aboveLimit, ids);
        Assert.DoesNotContain(_unrated, ids);
    }

    [Fact]
    public void HasParentalRatingFalse_Alone_KeepsOnlyUnrated()
    {
        var ids = _repository.GetItemIdsList(new InternalItemsQuery
        {
            HasParentalRating = false
        });

        Assert.DoesNotContain(_withinLimit, ids);
        Assert.DoesNotContain(_aboveLimit, ids);
        Assert.Contains(_unrated, ids);
    }

    private void Seed(JellyfinDbContext context)
    {
        AddItem(context, _withinLimit, "Within limit", 7);
        AddItem(context, _aboveLimit, "Above limit", 17);
        AddItem(context, _unrated, "Unrated", null);

        context.SaveChanges();
    }

    private void AddItem(JellyfinDbContext context, Guid id, string name, int? parentalRating)
    {
        context.BaseItems.Add(new BaseItemEntity
        {
            Id = id,
            Type = MovieType,
            Name = name,
            IsFolder = false,
            InheritedParentalRatingValue = parentalRating,
            UnratedType = UnratedItem.Movie.ToString()
        });
    }
}
