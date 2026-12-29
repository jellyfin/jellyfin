using System;
using System.Collections.Generic;
using System.Linq;
using Emby.Server.Implementations.Data;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Server.Implementations.Item;
using MediaBrowser.Controller.Entities;
using Xunit;
using LinkedChildType = Jellyfin.Database.Implementations.Entities.LinkedChildType;

namespace Jellyfin.Server.Implementations.Tests.Item;

/// <summary>
/// Covers which Series and Seasons the resumable filter returns, and that it finds them from the user's
/// data instead of visiting every episode in the library.
/// </summary>
public sealed class BaseItemRepositoryResumableFolderTests : SqliteDbTestFixture
{
    private const string BoxSetType = "MediaBrowser.Controller.Entities.Movies.BoxSet";
    private const string SeriesType = "MediaBrowser.Controller.Entities.TV.Series";
    private const string SeasonType = "MediaBrowser.Controller.Entities.TV.Season";
    private const string EpisodeType = "MediaBrowser.Controller.Entities.TV.Episode";

    private readonly QueryPlanRecorder _recorder;
    private readonly BaseItemRepository _repository;
    private readonly User _user = new("test", "auth-provider", "reset-provider");
    private readonly User _otherUser = new("other", "auth-provider", "reset-provider");

    public BaseItemRepositoryResumableFolderTests()
        : this(new QueryPlanRecorder())
    {
    }

    private BaseItemRepositoryResumableFolderTests(QueryPlanRecorder recorder)
        : base(recorder)
    {
        _recorder = recorder;
        using (var context = CreateDbContext())
        {
            context.Users.AddRange(_user, _otherUser);
            context.SaveChanges();
        }

        _repository = CreateBaseItemRepository(new ItemTypeLookup());
    }

    [Fact]
    public void InProgressEpisode_ReturnsItsSeasonAndSeries()
    {
        var show = AddShow(2);
        AddUserData(_user, show.Episodes[1], played: false, position: 100);
        AddShow(2);

        Assert.Equal(new[] { show.Series, show.Season, show.Episodes[1] }.ToHashSet(), GetResumable(_user));
    }

    [Fact]
    public void InProgressAlternateVersion_ReturnsItsSeasonAndSeries()
    {
        var show = AddShow(1);
        var alternate = AddEpisode(show.Series, show.Season, primaryVersionId: show.Episodes[0]);
        AddUserData(_user, alternate, played: false, position: 100);

        Assert.Equal(new[] { show.Series, show.Season, alternate }.ToHashSet(), GetResumable(_user));
    }

    [Fact]
    public void PartiallyWatched_ReturnsSeasonAndSeries()
    {
        var show = AddShow(2);
        AddUserData(_user, show.Episodes[0], played: true, position: 0);

        Assert.Equal(new[] { show.Series, show.Season }.ToHashSet(), GetResumable(_user));
    }

    [Fact]
    public void FullyWatched_ReturnsNothing()
    {
        var show = AddShow(2);
        AddUserData(_user, show.Episodes[0], played: true, position: 0);
        AddUserData(_user, show.Episodes[1], played: true, position: 0);

        Assert.Empty(GetResumable(_user));
    }

    [Fact]
    public void ProgressOfAnotherUser_ReturnsNothing()
    {
        var show = AddShow(2);
        AddUserData(_otherUser, show.Episodes[0], played: true, position: 0);
        AddUserData(_otherUser, show.Episodes[1], played: false, position: 100);

        Assert.Empty(GetResumable(_user));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LinkedDescendant_CountsForTheSeriesLinkingIt(bool linkSeason)
    {
        var show = AddShow(1);
        AddUserData(_user, show.Episodes[0], played: false, position: 100);
        var linking = AddFolder(SeriesType);
        AddLink(linking, linkSeason ? show.Season : show.Episodes[0]);

        // Only Series and Seasons are resumable, however their contents are reached.
        AddLink(AddFolder(BoxSetType), show.Series);

        Assert.Equal(new[] { show.Series, show.Season, show.Episodes[0], linking }.ToHashSet(), GetResumable(_user));
    }

    [Fact]
    public void Resumable_ReadsFoldersUpFromTheUserData()
    {
        _recorder.Commands.Clear();

        _repository.GetItemIdsList(new InternalItemsQuery(_user) { IsResumable = true });

        using var context = CreateDbContext();
        var plan = QueryPlanRecorder.Explain(context, Assert.Single(_recorder.Commands));

        Assert.Contains(plan, line => line.EndsWith("sqlite_autoindex_AncestorIds_1 (ItemId=?)", StringComparison.Ordinal));
    }

    private HashSet<Guid> GetResumable(User user)
    {
        var resumable = _repository.GetItemIdsList(new InternalItemsQuery(user) { IsResumable = true }).ToHashSet();
        var notResumable = _repository.GetItemIdsList(new InternalItemsQuery(user) { IsResumable = false });
        Assert.DoesNotContain(notResumable, resumable.Contains);

        return resumable;
    }

    private (Guid Series, Guid Season, Guid[] Episodes) AddShow(int episodeCount)
    {
        var series = AddFolder(SeriesType);
        var season = AddFolder(SeasonType, series);

        return (series, season, Enumerable.Range(0, episodeCount).Select(_ => AddEpisode(series, season)).ToArray());
    }

    private Guid AddFolder(string type, params Guid[] ancestorIds)
        => AddItem(new BaseItemEntity { Id = Guid.NewGuid(), Type = type, IsFolder = true }, ancestorIds);

    private Guid AddEpisode(Guid series, Guid season, Guid? primaryVersionId = null)
        => AddItem(new BaseItemEntity { Id = Guid.NewGuid(), Type = EpisodeType, PrimaryVersionId = primaryVersionId }, season, series);

    private Guid AddItem(BaseItemEntity item, params Guid[] ancestorIds)
    {
        using var context = CreateDbContext();
        context.BaseItems.Add(item);
        foreach (var ancestorId in ancestorIds)
        {
            context.AncestorIds.Add(new AncestorId { ItemId = item.Id, ParentItemId = ancestorId, Item = null!, ParentItem = null! });
        }

        context.SaveChanges();
        return item.Id;
    }

    private void AddLink(Guid parentId, Guid childId)
    {
        using var context = CreateDbContext();
        context.LinkedChildren.Add(new LinkedChildEntity { ParentId = parentId, ChildId = childId, ChildType = LinkedChildType.Manual });
        context.SaveChanges();
    }

    private void AddUserData(User user, Guid itemId, bool played, long position)
    {
        using var context = CreateDbContext();
        context.UserData.Add(new UserData
        {
            ItemId = itemId,
            UserId = user.Id,
            CustomDataKey = itemId.ToString("N"),
            Played = played,
            PlaybackPositionTicks = position,
            Item = null!,
            User = null!
        });
        context.SaveChanges();
    }
}
