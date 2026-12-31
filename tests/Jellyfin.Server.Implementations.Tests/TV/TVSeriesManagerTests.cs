using System;
using System.Collections.Generic;
using System.Linq;
using Emby.Server.Implementations.TV;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Querying;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.TV;

[Collection("LibraryManagerTests")]
public sealed class TVSeriesManagerTests : IDisposable
{
    private const string SeriesKey = "series";

    private readonly ILibraryManager? _previousLibraryManager;
    private readonly Mock<ILibraryManager> _libraryManager = new();
    private readonly Mock<IUserDataManager> _userDataManager = new();
    private readonly Dictionary<Guid, UserItemData> _userData = [];
    private readonly User _user = new("test", "default", "default");

    public TVSeriesManagerTests()
    {
        _previousLibraryManager = BaseItem.LibraryManager;

        // Resolves the (empty) alternate versions of the episodes
        BaseItem.LibraryManager = _libraryManager.Object;

        _libraryManager
            .Setup(m => m.GetNextUpSeriesKeys(It.IsAny<InternalItemsQuery>(), It.IsAny<IReadOnlyCollection<BaseItem>>(), It.IsAny<DateTime>()))
            .Returns([SeriesKey]);

        _userDataManager
            .Setup(m => m.GetUserData(It.IsAny<User>(), It.IsAny<BaseItem>()))
            .Returns((User _, BaseItem item) => _userData.GetValueOrDefault(item.Id));
        _userDataManager
            .Setup(m => m.GetUserDataBatch(It.IsAny<IReadOnlyList<BaseItem>>(), It.IsAny<User>()))
            .Returns((IReadOnlyList<BaseItem> items, User _) => items
                .Where(i => _userData.ContainsKey(i.Id))
                .ToDictionary(i => i.Id, i => _userData[i.Id]));
    }

    public void Dispose()
    {
        BaseItem.LibraryManager = _previousLibraryManager!;
    }

    [Fact]
    public void GetNextUp_UnwatchedSpecialReachedByNormalAndRewatching_IsReturnedOnce()
    {
        var finale = CreateEpisode(1, 10, played: true, lastPlayed: new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        var special = CreateEpisode(0, 6, played: false);
        special.AirsAfterSeasonNumber = 1;

        // The special airs after the finale
        SetupSort(finale, special);
        SetupBatch(new NextUpEpisodeBatchResult
        {
            LastWatched = finale,
            Specials = [special],
            LastWatchedForRewatching = finale
        });

        var result = CreateManager(displaySpecialsWithinSeasons: true).GetNextUp(CreateQuery(), [], new DtoOptions());

        var item = Assert.Single(result.Items);
        Assert.Equal(special.Id, item.Id);
    }

    [Fact]
    public void GetNextUp_DifferentNormalAndRewatchingEpisodes_ReturnsBoth()
    {
        var lastWatched = CreateEpisode(2, 1, played: true, lastPlayed: new DateTime(2026, 1, 3, 0, 0, 0, DateTimeKind.Utc));
        var nextUp = CreateEpisode(2, 2, played: false);
        var lastRewatched = CreateEpisode(1, 3, played: true, lastPlayed: new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        var nextRewatch = CreateEpisode(1, 4, played: true);

        SetupBatch(new NextUpEpisodeBatchResult
        {
            LastWatched = lastWatched,
            NextUp = nextUp,
            LastWatchedForRewatching = lastRewatched,
            NextPlayedForRewatching = nextRewatch
        });

        var result = CreateManager(displaySpecialsWithinSeasons: false).GetNextUp(CreateQuery(), [], new DtoOptions());

        Assert.Equal([nextUp.Id, nextRewatch.Id], result.Items.Select(i => i.Id));
    }

    private Episode CreateEpisode(int seasonNumber, int episodeNumber, bool played, DateTime? lastPlayed = null)
    {
        var episode = new Episode
        {
            Id = Guid.NewGuid(),
            ParentIndexNumber = seasonNumber,
            IndexNumber = episodeNumber
        };

        _userData[episode.Id] = new UserItemData
        {
            Key = episode.Id.ToString("N"),
            Played = played,
            PlayCount = played ? 1 : 0,
            LastPlayedDate = lastPlayed
        };

        return episode;
    }

    private void SetupSort(params Episode[] airedOrder)
    {
        _libraryManager
            .Setup(m => m.Sort(It.IsAny<IEnumerable<BaseItem>>(), It.IsAny<User?>(), It.IsAny<IEnumerable<(ItemSortBy OrderBy, SortOrder SortOrder)>>()))
            .Returns((IEnumerable<BaseItem> items, User? _, IEnumerable<(ItemSortBy OrderBy, SortOrder SortOrder)> _) =>
                items.OrderBy(i => Array.FindIndex(airedOrder, e => e.Id.Equals(i.Id))).ToList());
    }

    private void SetupBatch(NextUpEpisodeBatchResult batchResult)
    {
        _libraryManager
            .Setup(m => m.GetNextUpEpisodesBatch(It.IsAny<InternalItemsQuery>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<bool>(), It.IsAny<bool>()))
            .Returns(new Dictionary<string, NextUpEpisodeBatchResult> { [SeriesKey] = batchResult });
    }

    private NextUpQuery CreateQuery()
        => new()
        {
            User = _user,
            EnableResumable = true,
            EnableRewatching = true
        };

    private TVSeriesManager CreateManager(bool displaySpecialsWithinSeasons)
    {
        var configurationManager = new Mock<IServerConfigurationManager>();
        configurationManager
            .Setup(m => m.Configuration)
            .Returns(new ServerConfiguration { DisplaySpecialsWithinSeasons = displaySpecialsWithinSeasons });

        return new TVSeriesManager(_userDataManager.Object, _libraryManager.Object, configurationManager.Object);
    }
}
