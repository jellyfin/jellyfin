using System;
using System.Linq;
using Emby.Server.Implementations.Data;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Server.Implementations.Item;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Item;

public sealed class BaseItemRepositoryParentalRatingTests : SqliteDbTestFixture
{
    private const string MovieType = "MediaBrowser.Controller.Entities.Movies.Movie";
    private const string SeriesType = "MediaBrowser.Controller.Entities.TV.Series";

    private readonly BaseItemRepository _repository;

    private readonly Guid _ratedG = Guid.NewGuid();
    private readonly Guid _ratedPg = Guid.NewGuid();
    private readonly Guid _ratedPg13 = Guid.NewGuid();
    private readonly Guid _ratedR = Guid.NewGuid();
    private readonly Guid _unratedMovie = Guid.NewGuid();
    private readonly Guid _unratedSeries = Guid.NewGuid();

    public BaseItemRepositoryParentalRatingTests()
    {
        using (var ctx = CreateDbContext())
        {
            Seed(ctx);
        }

        _repository = CreateBaseItemRepository(new ItemTypeLookup());
    }

    [Fact]
    public void HasParentalRating_True_ExcludesUnratedItemsWhenMaxParentalRatingIsSet()
    {
        var ids = _repository.GetItemIdsList(new InternalItemsQuery
        {
            HasParentalRating = true,
            MaxParentalRating = new ParentalRatingScore(13, null)
        });

        Assert.Equal(new[] { _ratedG, _ratedPg, _ratedPg13 }.Order(), ids.Order());
    }

    [Fact]
    public void HasParentalRating_True_RespectsUserMaxParentalRatingAndBlockUnratedItems()
    {
        var user = new User("child", "auth", "reset")
        {
            MaxParentalRatingScore = 10
        };
        user.SetPreference(PreferenceKind.BlockUnratedItems, [UnratedItem.Movie, UnratedItem.Series]);

        var ids = _repository.GetItemIdsList(new InternalItemsQuery(user)
        {
            HasParentalRating = true
        });

        Assert.Equal(new[] { _ratedG, _ratedPg }.Order(), ids.Order());
    }

    [Fact]
    public void HasParentalRating_True_WithMinAndMaxParentalRating_ExcludesUnratedItems()
    {
        var ids = _repository.GetItemIdsList(new InternalItemsQuery
        {
            HasParentalRating = true,
            MinParentalRating = new ParentalRatingScore(10, null),
            MaxParentalRating = new ParentalRatingScore(13, null)
        });

        Assert.Equal(new[] { _ratedPg, _ratedPg13 }.Order(), ids.Order());
    }

    [Fact]
    public void HasParentalRating_False_ExcludesRatedItemsAndRespectsBlockUnratedItems()
    {
        var user = new User("child", "auth", "reset")
        {
            MaxParentalRatingScore = 10
        };
        user.SetPreference(PreferenceKind.BlockUnratedItems, [UnratedItem.Movie]);

        var ids = _repository.GetItemIdsList(new InternalItemsQuery(user)
        {
            HasParentalRating = false
        });

        Assert.Equal([_unratedSeries], ids);
    }

    [Fact]
    public void HasParentalRating_Null_PreservesBlockUnratedItemsAndMaxRating()
    {
        var user = new User("child", "auth", "reset")
        {
            MaxParentalRatingScore = 10
        };
        user.SetPreference(PreferenceKind.BlockUnratedItems, [UnratedItem.Movie]);

        var ids = _repository.GetItemIdsList(new InternalItemsQuery(user));

        Assert.Equal(new[] { _ratedG, _ratedPg, _unratedSeries }.Order(), ids.Order());
    }

    private static void AddItem(JellyfinDbContext context, Guid id, string type, string name, int? ratingScore, string unratedType, bool isFolder = false)
    {
        context.BaseItems.Add(new BaseItemEntity
        {
            Id = id,
            Type = type,
            Name = name,
            IsFolder = isFolder,
            PresentationUniqueKey = id.ToString("N"),
            InheritedParentalRatingValue = ratingScore,
            UnratedType = unratedType
        });
    }

    private void Seed(JellyfinDbContext context)
    {
        AddItem(context, _ratedG, MovieType, "G Movie", 0, UnratedItem.Movie.ToString());
        AddItem(context, _ratedPg, MovieType, "PG Movie", 10, UnratedItem.Movie.ToString());
        AddItem(context, _ratedPg13, MovieType, "PG-13 Movie", 13, UnratedItem.Movie.ToString());
        AddItem(context, _ratedR, MovieType, "R Movie", 17, UnratedItem.Movie.ToString());
        AddItem(context, _unratedMovie, MovieType, "Unrated Movie", null, UnratedItem.Movie.ToString());
        AddItem(context, _unratedSeries, SeriesType, "Unrated Series", null, UnratedItem.Series.ToString(), isFolder: true);
        context.SaveChanges();
    }
}
