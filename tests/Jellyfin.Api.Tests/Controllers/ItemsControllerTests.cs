using System;
using System.Globalization;
using System.Security.Claims;
using System.Threading.Tasks;
using Jellyfin.Api.Constants;
using Jellyfin.Api.Controllers;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.Querying;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Api.Tests.Controllers;

[Collection("LibraryManagerTests")]
public sealed class ItemsControllerTests : IDisposable
{
    private readonly ILibraryManager? _previousLibraryManager;
    private readonly IServerConfigurationManager? _previousConfigurationManager;

    public ItemsControllerTests()
    {
        _previousLibraryManager = BaseItem.LibraryManager;
        _previousConfigurationManager = BaseItem.ConfigurationManager;
    }

    public void Dispose()
    {
        BaseItem.LibraryManager = _previousLibraryManager!;
        BaseItem.ConfigurationManager = _previousConfigurationManager!;
    }

    [Fact]
    public async Task GetItems_WhenMaxOfficialRatingIsHigherThanUserLimit_KeepsUserLimit()
    {
        var capturedQuery = await ExecuteGetItemsAsync(
            userMaxRating: 10,
            userMaxSubRating: null,
            maxOfficialRating: "13",
            resolvedMaxRating: new ParentalRatingScore(13, null),
            hasParentalRating: true);

        Assert.NotNull(capturedQuery.MaxParentalRating);
        Assert.Equal(10, capturedQuery.MaxParentalRating.Score);
        Assert.Null(capturedQuery.MaxParentalRating.SubScore);
        Assert.True(capturedQuery.HasParentalRating);
    }

    [Fact]
    public async Task GetItems_WhenMaxOfficialRatingIsUnknown_KeepsUserLimit()
    {
        var capturedQuery = await ExecuteGetItemsAsync(
            userMaxRating: 10,
            userMaxSubRating: 0,
            maxOfficialRating: "unrated",
            resolvedMaxRating: null,
            hasParentalRating: true);

        Assert.NotNull(capturedQuery.MaxParentalRating);
        Assert.Equal(10, capturedQuery.MaxParentalRating.Score);
        Assert.Equal(0, capturedQuery.MaxParentalRating.SubScore);
    }

    [Fact]
    public async Task GetItems_WhenMaxOfficialRatingIsStricterThanUserLimit_AppliesStricterLimit()
    {
        var capturedQuery = await ExecuteGetItemsAsync(
            userMaxRating: 13,
            userMaxSubRating: null,
            maxOfficialRating: "PG",
            resolvedMaxRating: new ParentalRatingScore(10, 0),
            hasParentalRating: true);

        Assert.NotNull(capturedQuery.MaxParentalRating);
        Assert.Equal(10, capturedQuery.MaxParentalRating.Score);
        Assert.Equal(0, capturedQuery.MaxParentalRating.SubScore);
    }

    [Fact]
    public async Task GetItems_WhenMaxOfficialRatingHasSameScoreAndLowerSubScore_AppliesStricterLimit()
    {
        var capturedQuery = await ExecuteGetItemsAsync(
            userMaxRating: 10,
            userMaxSubRating: 1,
            maxOfficialRating: "PG",
            resolvedMaxRating: new ParentalRatingScore(10, 0),
            hasParentalRating: null);

        Assert.NotNull(capturedQuery.MaxParentalRating);
        Assert.Equal(10, capturedQuery.MaxParentalRating.Score);
        Assert.Equal(0, capturedQuery.MaxParentalRating.SubScore);
    }

    [Fact]
    public async Task GetItems_WhenUserHasNoLimit_AppliesRequestedMaxOfficialRating()
    {
        var capturedQuery = await ExecuteGetItemsAsync(
            userMaxRating: null,
            userMaxSubRating: null,
            maxOfficialRating: "13",
            resolvedMaxRating: new ParentalRatingScore(13, null),
            hasParentalRating: true);

        Assert.NotNull(capturedQuery.MaxParentalRating);
        Assert.Equal(13, capturedQuery.MaxParentalRating.Score);
        Assert.True(capturedQuery.HasParentalRating);
    }

    private static async Task<InternalItemsQuery> ExecuteGetItemsAsync(
        int? userMaxRating,
        int? userMaxSubRating,
        string? maxOfficialRating,
        ParentalRatingScore? resolvedMaxRating,
        bool? hasParentalRating)
    {
        var user = new User("child", "auth", "reset")
        {
            MaxParentalRatingScore = userMaxRating,
            MaxParentalRatingSubScore = userMaxSubRating
        };
        user.SetPreference(PreferenceKind.BlockUnratedItems, [UnratedItem.Movie]);

        var userManagerMock = new Mock<IUserManager>();
        userManagerMock.Setup(m => m.GetUserById(user.Id)).Returns(user);

        var configManagerMock = new Mock<IServerConfigurationManager>();
        configManagerMock.Setup(m => m.Configuration).Returns(new ServerConfiguration());
        BaseItem.ConfigurationManager = configManagerMock.Object;

        var userRoot = new UserRootFolder { Id = Guid.NewGuid() };
        InternalItemsQuery? capturedQuery = null;

        var libraryManagerMock = new Mock<ILibraryManager>();
        libraryManagerMock.Setup(m => m.GetUserRootFolder()).Returns(userRoot);
        libraryManagerMock.Setup(m => m.GetParentItem(null, user.Id)).Returns(userRoot);
        libraryManagerMock
            .Setup(m => m.GetItemsResult(It.IsAny<InternalItemsQuery>()))
            .Callback<InternalItemsQuery>(q => capturedQuery = q)
            .Returns(new QueryResult<BaseItem>());
        BaseItem.LibraryManager = libraryManagerMock.Object;

        var localizationMock = new Mock<ILocalizationManager>();
        if (maxOfficialRating is not null)
        {
            localizationMock.Setup(m => m.GetRatingScore(maxOfficialRating, null)).Returns(resolvedMaxRating);
        }

        var dtoServiceMock = new Mock<IDtoService>();
        dtoServiceMock
            .Setup(m => m.GetBaseItemDtos(It.IsAny<System.Collections.Generic.IReadOnlyList<BaseItem>>(), It.IsAny<DtoOptions>(), user, It.IsAny<BaseItem?>()))
            .Returns([]);

        var controller = new ItemsController(
            userManagerMock.Object,
            libraryManagerMock.Object,
            localizationMock.Object,
            dtoServiceMock.Object,
            Mock.Of<ILogger<ItemsController>>(),
            Mock.Of<ISessionManager>(),
            Mock.Of<IUserDataManager>(),
            Mock.Of<ISearchManager>())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(InternalClaimTypes.UserId, user.Id.ToString("N", CultureInfo.InvariantCulture))]))
                }
            }
        };

        var result = await controller.GetItems(
            userId: user.Id,
            maxOfficialRating: maxOfficialRating,
            hasThemeSong: null,
            hasThemeVideo: null,
            hasSubtitles: null,
            hasSpecialFeature: null,
            hasTrailer: null,
            adjacentTo: null,
            indexNumber: null,
            parentIndexNumber: null,
            hasParentalRating: hasParentalRating,
            isHd: null,
            is4K: null,
            locationTypes: [],
            excludeLocationTypes: [],
            isMissing: null,
            isUnaired: null,
            minCommunityRating: null,
            minCriticRating: null,
            minPremiereDate: null,
            minDateLastSaved: null,
            minDateLastSavedForUser: null,
            maxPremiereDate: null,
            hasOverview: null,
            hasImdbId: null,
            hasTmdbId: null,
            hasTvdbId: null,
            isMovie: null,
            isSeries: null,
            isNews: null,
            isKids: null,
            isSports: null,
            excludeItemIds: [],
            startIndex: null,
            limit: null,
            recursive: true,
            searchTerm: null,
            sortOrder: [],
            parentId: null,
            fields: [],
            excludeItemTypes: [],
            includeItemTypes: [BaseItemKind.Movie],
            filters: [],
            isFavorite: null,
            mediaTypes: [],
            imageTypes: [],
            sortBy: [],
            isPlayed: null,
            genres: [],
            officialRatings: [],
            tags: [],
            years: [],
            enableUserData: null,
            imageTypeLimit: null,
            enableImageTypes: [],
            person: null,
            personIds: [],
            personTypes: [],
            studios: [],
            artists: [],
            excludeArtistIds: [],
            artistIds: [],
            albumArtistIds: [],
            contributingArtistIds: [],
            albums: [],
            albumIds: [],
            ids: [],
            videoTypes: [],
            minOfficialRating: null,
            isLocked: null,
            isPlaceHolder: null,
            hasOfficialRating: null,
            collapseBoxSetItems: null,
            minWidth: null,
            minHeight: null,
            maxWidth: null,
            maxHeight: null,
            is3D: null,
            seriesStatus: [],
            nameStartsWithOrGreater: null,
            nameStartsWith: null,
            nameLessThan: null,
            studioIds: [],
            genreIds: [],
            audioLanguages: [],
            subtitleLanguages: []);

        Assert.NotNull(result.Value);
        Assert.NotNull(capturedQuery);
        return capturedQuery;
    }
}
