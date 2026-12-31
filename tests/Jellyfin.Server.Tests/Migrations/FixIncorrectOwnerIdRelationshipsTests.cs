using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Locking;
using Jellyfin.Database.Providers.Sqlite;
using Jellyfin.Server.Implementations.Item;
using Jellyfin.Server.Migrations.Routines;
using Jellyfin.Server.ServerSetupApp;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Model.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Tests.Migrations;

public sealed class FixIncorrectOwnerIdRelationshipsTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<JellyfinDbContext> _dbOptions;
    private readonly Guid _userId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    public FixIncorrectOwnerIdRelationshipsTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        _dbOptions = new DbContextOptionsBuilder<JellyfinDbContext>()
            .UseSqlite(_connection)
            .Options;

        using var context = CreateDbContext();
        context.Database.EnsureCreated();
        context.Users.Add(new User("user", "auth-provider", "reset-provider") { Id = _userId });
        context.SaveChanges();
    }

    public void Dispose() => _connection.Dispose();

    [Fact]
    public async Task PerformAsync_ActiveLibraryRootSharingPathWithHistoricalSeries_PreservesRootChildrenAndUserData()
    {
        var aggregateRoot = Entity(typeof(AggregateFolder), "/config/root");
        var activeTvRoot = Entity(typeof(Folder), "/mnt/store/tv", parentId: aggregateRoot.Id, dateCreated: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var activeSeries = Entity(typeof(Series), "/mnt/store/tv/ShowA", parentId: activeTvRoot.Id);
        var activeSeason = Entity(typeof(Season), "/mnt/store/tv/ShowA/Season 1", parentId: activeSeries.Id);
        var activeEpisode = Entity(typeof(Episode), "/mnt/store/tv/ShowA/Season 1/S01E01.mkv", parentId: activeSeason.Id);

        var historicalParent = Entity(typeof(Folder), "/mnt/store");
        var historicalSeries = Entity(typeof(Series), "/mnt/store/tv", parentId: historicalParent.Id, dateCreated: new DateTime(2025, 11, 1, 0, 0, 0, DateTimeKind.Utc));
        var historicalSeason = Entity(typeof(Season), "/mnt/store/tv/Season 1", parentId: historicalSeries.Id);
        var historicalEpisode = Entity(typeof(Episode), "/mnt/store/tv/Season 1/S01E01.mkv", parentId: historicalSeason.Id);

        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.AddRange(
                aggregateRoot,
                activeTvRoot,
                activeSeries,
                activeSeason,
                activeEpisode,
                historicalParent,
                historicalSeries,
                historicalSeason,
                historicalEpisode);
            ctx.AncestorIds.AddRange(
                Ancestor(activeTvRoot, activeSeries),
                Ancestor(activeTvRoot, activeSeason),
                Ancestor(activeTvRoot, activeEpisode),
                Ancestor(historicalSeries, historicalSeason),
                Ancestor(historicalSeries, historicalEpisode));
            ctx.UserData.Add(CreateUserData(activeEpisode.Id, "ep-showa-s01e01", played: true, positionTicks: 12_345_000));
            ctx.UserData.Add(CreateUserData(historicalEpisode.Id, "ep-hist-s01e01", played: false, positionTicks: 500));
            await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await CreateMigration().PerformAsync(TestContext.Current.CancellationToken);

        using (var ctx = CreateDbContext())
        {
            AssertExists(ctx, activeTvRoot.Id);
            AssertExists(ctx, activeSeries.Id);
            AssertExists(ctx, activeSeason.Id);
            AssertExists(ctx, activeEpisode.Id);
            AssertExists(ctx, historicalSeries.Id);
            AssertExists(ctx, historicalEpisode.Id);

            var activeUserData = ctx.UserData.Single(u => u.ItemId.Equals(activeEpisode.Id));
            Assert.True(activeUserData.Played);
            Assert.Equal(12_345_000, activeUserData.PlaybackPositionTicks);
        }
    }

    [Fact]
    public async Task PerformAsync_ConfiguredLibraryLocationWithoutAggregateParent_PreservesFolderAndChildren()
    {
        var moviesRoot = Entity(typeof(Folder), "/mnt/store/movies", dateCreated: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var movie = Entity(typeof(Movie), "/mnt/store/movies/Film.mkv", parentId: moviesRoot.Id);
        var historicalSeries = Entity(typeof(Series), "/mnt/store/movies", dateCreated: new DateTime(2025, 11, 1, 0, 0, 0, DateTimeKind.Utc));

        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.AddRange(moviesRoot, movie, historicalSeries);
            ctx.UserData.Add(CreateUserData(movie.Id, "movie-film", played: true, positionTicks: 0));
            await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var virtualFolders = new List<VirtualFolderInfo>
        {
            new() { Name = "Movies", Locations = ["/mnt/store/movies/"] }
        };

        await CreateMigration(virtualFolders).PerformAsync(TestContext.Current.CancellationToken);

        using (var ctx = CreateDbContext())
        {
            AssertExists(ctx, moviesRoot.Id);
            AssertExists(ctx, movie.Id);
            AssertExists(ctx, historicalSeries.Id);
            Assert.Single(ctx.UserData.Where(u => u.ItemId.Equals(movie.Id)));
        }
    }

    [Fact]
    public async Task PerformAsync_SeriesAndSeasonSharingPath_PreservesBothAndEpisodes()
    {
        var series = Entity(typeof(Series), "/mnt/store/tv/MiniSeries", dateCreated: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var season = Entity(typeof(Season), "/mnt/store/tv/MiniSeries", parentId: series.Id, dateCreated: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var episode = Entity(typeof(Episode), "/mnt/store/tv/MiniSeries/S01E01.mkv", parentId: season.Id);

        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.AddRange(series, season, episode);
            ctx.AncestorIds.AddRange(Ancestor(series, season), Ancestor(series, episode), Ancestor(season, episode));
            ctx.UserData.Add(CreateUserData(episode.Id, "ep-mini-1", played: true, positionTicks: 0));
            await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await CreateMigration().PerformAsync(TestContext.Current.CancellationToken);

        using (var ctx = CreateDbContext())
        {
            AssertExists(ctx, series.Id);
            AssertExists(ctx, season.Id);
            AssertExists(ctx, episode.Id);
            Assert.Single(ctx.UserData.Where(u => u.ItemId.Equals(episode.Id)));
        }
    }

    [Fact]
    public async Task PerformAsync_MovieAndEpisodeSharingPath_PreservesBoth()
    {
        var movieParent = Entity(typeof(Folder), "/mnt/store/movies");
        var episodeParent = Entity(typeof(Season), "/mnt/store/tv/Show/Season 1");
        var movie = Entity(typeof(Movie), "/mnt/store/movies/Shared.mkv", parentId: movieParent.Id, dateCreated: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var episode = Entity(typeof(Episode), "/mnt/store/movies/Shared.mkv", parentId: episodeParent.Id, dateCreated: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.AddRange(movieParent, episodeParent, movie, episode);
            ctx.UserData.Add(CreateUserData(movie.Id, "movie-shared", played: true, positionTicks: 0));
            await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await CreateMigration().PerformAsync(TestContext.Current.CancellationToken);

        using (var ctx = CreateDbContext())
        {
            AssertExists(ctx, movie.Id);
            AssertExists(ctx, episode.Id);
            Assert.Single(ctx.UserData.Where(u => u.ItemId.Equals(movie.Id)));
        }
    }

    [Fact]
    public async Task PerformAsync_PersonGenreUserViewAndCollectionFolderSharingPaths_AreIgnored()
    {
        var userRoot = Entity(typeof(UserRootFolder), "/config/root/default");
        var collectionFolder = Entity(typeof(CollectionFolder), "/config/root/default/Movies", parentId: userRoot.Id, dateCreated: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var shadowUserView = Entity(typeof(UserView), "/config/root/default/Movies", dateCreated: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var namedUserView1 = Entity(typeof(UserView), "/mnt/store/tv", dateCreated: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var namedUserView2 = Entity(typeof(UserView), "/mnt/store/tv", dateCreated: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var person1 = Entity(typeof(Person), "/config/metadata/People/A/Actor");
        var person2 = Entity(typeof(Person), "/config/metadata/People/A/Actor");
        var genre1 = Entity(typeof(Genre), "/config/metadata/Genre/Drama");
        var genre2 = Entity(typeof(Genre), "/config/metadata/Genre/Drama");

        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.AddRange(
                userRoot,
                collectionFolder,
                shadowUserView,
                namedUserView1,
                namedUserView2,
                person1,
                person2,
                genre1,
                genre2);
            await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await CreateMigration().PerformAsync(TestContext.Current.CancellationToken);

        using (var ctx = CreateDbContext())
        {
            AssertExists(ctx, collectionFolder.Id);
            AssertExists(ctx, shadowUserView.Id);
            AssertExists(ctx, namedUserView1.Id);
            AssertExists(ctx, namedUserView2.Id);
            AssertExists(ctx, person1.Id);
            AssertExists(ctx, person2.Id);
            AssertExists(ctx, genre1.Id);
            AssertExists(ctx, genre2.Id);
        }
    }

    [Fact]
    public async Task PerformAsync_NullEmptyAndWhitespacePaths_AreIgnored()
    {
        var nullMovie1 = Entity(typeof(Movie), null);
        var nullMovie2 = Entity(typeof(Movie), null);
        var emptyMovie1 = Entity(typeof(Movie), string.Empty);
        var emptyMovie2 = Entity(typeof(Movie), string.Empty);
        var whitespaceFolder1 = Entity(typeof(Folder), "   ");
        var whitespaceFolder2 = Entity(typeof(Folder), "   ");

        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.AddRange(
                nullMovie1,
                nullMovie2,
                emptyMovie1,
                emptyMovie2,
                whitespaceFolder1,
                whitespaceFolder2);
            await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await CreateMigration().PerformAsync(TestContext.Current.CancellationToken);

        using (var ctx = CreateDbContext())
        {
            AssertExists(ctx, nullMovie1.Id);
            AssertExists(ctx, nullMovie2.Id);
            AssertExists(ctx, emptyMovie1.Id);
            AssertExists(ctx, emptyMovie2.Id);
            AssertExists(ctx, whitespaceFolder1.Id);
            AssertExists(ctx, whitespaceFolder2.Id);
        }
    }

    [Fact]
    public async Task PerformAsync_VideoAndMovieSharingPath_KeepsMovieAndDeletesDuplicateVideos()
    {
        var movie = Entity(typeof(Movie), "/mnt/movies/Inception.mkv", dateCreated: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var duplicateVideo1 = Entity(typeof(Video), "/mnt/movies/Inception.mkv", dateCreated: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var duplicateVideo2 = Entity(typeof(Video), "/mnt/movies/Inception.mkv", dateCreated: new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc));

        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.AddRange(movie, duplicateVideo1, duplicateVideo2);
            ctx.UserData.Add(CreateUserData(movie.Id, "movie-inception", played: true, positionTicks: 0));
            await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await CreateMigration().PerformAsync(TestContext.Current.CancellationToken);

        using (var ctx = CreateDbContext())
        {
            AssertExists(ctx, movie.Id);
            AssertDeleted(ctx, duplicateVideo1.Id);
            AssertDeleted(ctx, duplicateVideo2.Id);
            Assert.Single(ctx.UserData.Where(u => u.ItemId.Equals(movie.Id)));
        }
    }

    [Fact]
    public async Task PerformAsync_StaleChildlessNonRootFolderAndSeries_KeepsSeriesAndDeletesStaleFolder()
    {
        var aggregateRoot = Entity(typeof(AggregateFolder), "/config/root");
        var tvRoot = Entity(typeof(Folder), "/mnt/store/tv", parentId: aggregateRoot.Id);
        var series = Entity(typeof(Series), "/mnt/store/tv/Breaking Bad", parentId: tvRoot.Id, dateCreated: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var season = Entity(typeof(Season), "/mnt/store/tv/Breaking Bad/Season 1", parentId: series.Id);
        var staleFolder = Entity(typeof(Folder), "/mnt/store/tv/Breaking Bad", parentId: tvRoot.Id, dateCreated: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.AddRange(aggregateRoot, tvRoot, series, season, staleFolder);
            ctx.AncestorIds.Add(Ancestor(series, season));
            await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await CreateMigration().PerformAsync(TestContext.Current.CancellationToken);

        using (var ctx = CreateDbContext())
        {
            AssertExists(ctx, tvRoot.Id);
            AssertExists(ctx, series.Id);
            AssertExists(ctx, season.Id);
            AssertDeleted(ctx, staleFolder.Id);
        }
    }

    [Fact]
    public async Task PerformAsync_NonRootFolderAndSeriesBothWithChildren_SkipsWithoutCascadeDelete()
    {
        var tvRoot = Entity(typeof(Folder), "/mnt/store/tv");
        var folder = Entity(typeof(Folder), "/mnt/store/tv/Ambiguous", parentId: tvRoot.Id);
        var folderChild = Entity(typeof(Video), "/mnt/store/tv/Ambiguous/clip.mkv", parentId: folder.Id);
        var series = Entity(typeof(Series), "/mnt/store/tv/Ambiguous", parentId: tvRoot.Id);
        var seriesChild = Entity(typeof(Season), "/mnt/store/tv/Ambiguous/Season 1", parentId: series.Id);

        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.AddRange(tvRoot, folder, folderChild, series, seriesChild);
            await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await CreateMigration().PerformAsync(TestContext.Current.CancellationToken);

        using (var ctx = CreateDbContext())
        {
            AssertExists(ctx, folder.Id);
            AssertExists(ctx, folderChild.Id);
            AssertExists(ctx, series.Id);
            AssertExists(ctx, seriesChild.Id);
        }
    }

    [Fact]
    public async Task PerformAsync_SameTypeDuplicateMovies_KeepsItemWithUserData()
    {
        var olderWatchedMovie = Entity(typeof(Movie), "/mnt/movies/Matrix.mkv", dateCreated: new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var newerUnwatchedMovie = Entity(typeof(Movie), "/mnt/movies/Matrix.mkv", dateCreated: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.AddRange(olderWatchedMovie, newerUnwatchedMovie);
            ctx.UserData.Add(CreateUserData(olderWatchedMovie.Id, "movie-matrix", played: true, positionTicks: 500_000));
            await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await CreateMigration().PerformAsync(TestContext.Current.CancellationToken);

        using (var ctx = CreateDbContext())
        {
            AssertExists(ctx, olderWatchedMovie.Id);
            AssertDeleted(ctx, newerUnwatchedMovie.Id);
            var userData = ctx.UserData.Single(u => u.ItemId.Equals(olderWatchedMovie.Id));
            Assert.True(userData.Played);
            Assert.Equal(500_000, userData.PlaybackPositionTicks);
        }
    }

    [Fact]
    public async Task PerformAsync_AlternateVersionWithBogusOwnerIdPointingToDuplicateVideo_ClearsOwnerIdBeforeDeletingDuplicate()
    {
        var primaryMovie = Entity(typeof(Movie), "/mnt/movies/Dune - 1080p.mkv");
        var duplicateVideo = Entity(typeof(Video), "/mnt/movies/Dune - 1080p.mkv");
        var alternateVersionMovie = Entity(typeof(Movie), "/mnt/movies/Dune - 4K.mkv", ownerId: duplicateVideo.Id);

        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.AddRange(primaryMovie, duplicateVideo, alternateVersionMovie);
            ctx.UserData.Add(CreateUserData(alternateVersionMovie.Id, "movie-dune-4k", played: false, positionTicks: 9_000_000));
            await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await CreateMigration().PerformAsync(TestContext.Current.CancellationToken);

        using (var ctx = CreateDbContext())
        {
            AssertExists(ctx, primaryMovie.Id);
            AssertDeleted(ctx, duplicateVideo.Id);

            var survivingAlt = ctx.BaseItems.Single(b => b.Id.Equals(alternateVersionMovie.Id));
            Assert.Null(survivingAlt.OwnerId);

            var altUserData = ctx.UserData.Single(u => u.ItemId.Equals(alternateVersionMovie.Id));
            Assert.Equal(9_000_000, altUserData.PlaybackPositionTicks);
        }
    }

    [Fact]
    public async Task PerformAsync_BothDuplicateCandidatesOwnExtras_SkipsWithoutDeletingExtras()
    {
        var movie1 = Entity(typeof(Movie), "/mnt/movies/Alien.mkv", dateCreated: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var movie2 = Entity(typeof(Movie), "/mnt/movies/Alien.mkv", dateCreated: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var trailer1 = Entity(typeof(Video), "/mnt/movies/trailers/Alien-1.mkv", ownerId: movie1.Id, extraType: BaseItemExtraType.Trailer);
        var trailer2 = Entity(typeof(Video), "/mnt/movies/trailers/Alien-2.mkv", ownerId: movie2.Id, extraType: BaseItemExtraType.Trailer);

        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.AddRange(movie1, movie2, trailer1, trailer2);
            await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await CreateMigration().PerformAsync(TestContext.Current.CancellationToken);

        using (var ctx = CreateDbContext())
        {
            AssertExists(ctx, movie1.Id);
            AssertExists(ctx, movie2.Id);
            AssertExists(ctx, trailer1.Id);
            AssertExists(ctx, trailer2.Id);
        }
    }

    [Fact]
    public async Task PerformAsync_VirtualizedLibraryLocationPath_PreservesConfiguredRootRecord()
    {
        var moviesRoot = Entity(typeof(Folder), "%AppDataPath%/movies", dateCreated: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var historicalSeries = Entity(typeof(Series), "%AppDataPath%/movies", dateCreated: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.AddRange(moviesRoot, historicalSeries);
            await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var virtualFolders = new List<VirtualFolderInfo>
        {
            new() { Name = "Movies", Locations = ["/config/data/movies/"] }
        };

        await CreateMigration(virtualFolders).PerformAsync(TestContext.Current.CancellationToken);

        using (var ctx = CreateDbContext())
        {
            AssertExists(ctx, moviesRoot.Id);
            AssertExists(ctx, historicalSeries.Id);
        }
    }

    [Fact]
    public async Task PerformAsync_VideoWithUserDataAndMovieWithoutUserData_PreservesVideoAndUserData()
    {
        var olderMovie = Entity(typeof(Movie), "/mnt/movies/Interstellar.mkv", dateCreated: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var newerWatchedVideo = Entity(typeof(Video), "/mnt/movies/Interstellar.mkv", dateCreated: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.AddRange(olderMovie, newerWatchedVideo);
            ctx.UserData.Add(CreateUserData(newerWatchedVideo.Id, "video-interstellar", played: true, positionTicks: 4_200_000));
            await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await CreateMigration().PerformAsync(TestContext.Current.CancellationToken);

        using (var ctx = CreateDbContext())
        {
            AssertExists(ctx, newerWatchedVideo.Id);
            AssertDeleted(ctx, olderMovie.Id);
            var userData = ctx.UserData.Single(u => u.ItemId.Equals(newerWatchedVideo.Id));
            Assert.True(userData.Played);
            Assert.Equal(4_200_000, userData.PlaybackPositionTicks);
        }
    }

    [Fact]
    public async Task PerformAsync_AlternateVersionPrimaryLinkedViaParentId_PreservesPrimaryAndVersionLink()
    {
        var primaryMovie = Entity(typeof(Movie), "/mnt/movies/BladeRunner - 1080p.mkv", dateCreated: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var newerDuplicateMovie = Entity(typeof(Movie), "/mnt/movies/BladeRunner - 1080p.mkv", dateCreated: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var alternateVersion = Entity(typeof(Movie), "/mnt/movies/BladeRunner - 4K.mkv", ownerId: primaryMovie.Id, dateCreated: new DateTime(2025, 1, 2, 0, 0, 0, DateTimeKind.Utc));

        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.AddRange(primaryMovie, newerDuplicateMovie, alternateVersion);
            ctx.LinkedChildren.Add(new LinkedChildEntity
            {
                ParentId = primaryMovie.Id,
                ChildId = alternateVersion.Id,
                ChildType = Jellyfin.Database.Implementations.Entities.LinkedChildType.LocalAlternateVersion
            });
            await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await CreateMigration().PerformAsync(TestContext.Current.CancellationToken);

        using (var ctx = CreateDbContext())
        {
            AssertExists(ctx, primaryMovie.Id);
            AssertDeleted(ctx, newerDuplicateMovie.Id);
            AssertExists(ctx, alternateVersion.Id);

            var survivingAlt = ctx.BaseItems.Single(b => b.Id.Equals(alternateVersion.Id));
            Assert.Null(survivingAlt.OwnerId);
            Assert.Equal(primaryMovie.Id, survivingAlt.PrimaryVersionId);
            Assert.Single(ctx.LinkedChildren.Where(lc => lc.ParentId.Equals(primaryMovie.Id) && lc.ChildId.Equals(alternateVersion.Id)));
        }
    }

    [Fact]
    public async Task PerformAsync_PlaylistLinkedDuplicateViaChildId_ProtectsPlaylistMembership()
    {
        var playlist = Entity(typeof(Playlist), "/config/data/playlists/Favorites");

        // Equal UserData: older playlist-linked duplicate wins and unlinked newer duplicate is deleted.
        var olderPlaylistMovie = Entity(typeof(Movie), "/mnt/movies/Heat.mkv", dateCreated: new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var newerUnlinkedMovie = Entity(typeof(Movie), "/mnt/movies/Heat.mkv", dateCreated: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        // Split state: older duplicate has UserData while newer duplicate is in a playlist -> skip deletion to protect both.
        var olderWatchedMovie = Entity(typeof(Movie), "/mnt/movies/Arrival.mkv", dateCreated: new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var newerPlaylistMovie = Entity(typeof(Movie), "/mnt/movies/Arrival.mkv", dateCreated: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.AddRange(playlist, olderPlaylistMovie, newerUnlinkedMovie, olderWatchedMovie, newerPlaylistMovie);
            ctx.UserData.Add(CreateUserData(olderWatchedMovie.Id, "movie-arrival", played: true, positionTicks: 1_500_000));
            ctx.LinkedChildren.AddRange(
                new LinkedChildEntity
                {
                    ParentId = playlist.Id,
                    ChildId = olderPlaylistMovie.Id,
                    ChildType = Jellyfin.Database.Implementations.Entities.LinkedChildType.Manual,
                    SortOrder = 0
                },
                new LinkedChildEntity
                {
                    ParentId = playlist.Id,
                    ChildId = newerPlaylistMovie.Id,
                    ChildType = Jellyfin.Database.Implementations.Entities.LinkedChildType.Manual,
                    SortOrder = 1
                });
            await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await CreateMigration().PerformAsync(TestContext.Current.CancellationToken);

        using (var ctx = CreateDbContext())
        {
            AssertExists(ctx, olderPlaylistMovie.Id);
            AssertDeleted(ctx, newerUnlinkedMovie.Id);
            Assert.Single(ctx.LinkedChildren.Where(lc => lc.ParentId.Equals(playlist.Id) && lc.ChildId.Equals(olderPlaylistMovie.Id)));

            AssertExists(ctx, olderWatchedMovie.Id);
            AssertExists(ctx, newerPlaylistMovie.Id);
            Assert.Single(ctx.LinkedChildren.Where(lc => lc.ParentId.Equals(playlist.Id) && lc.ChildId.Equals(newerPlaylistMovie.Id)));
            var userData = ctx.UserData.Single(u => u.ItemId.Equals(olderWatchedMovie.Id));
            Assert.True(userData.Played);
            Assert.Equal(1_500_000, userData.PlaybackPositionTicks);
        }
    }

    [Fact]
    public async Task PerformAsync_BothDuplicateMoviesHaveUserDataForDifferentUsers_SkipsWithoutDeletingEither()
    {
        var secondUserId = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var playlist = Entity(typeof(Playlist), "/config/data/playlists/Watchlist");
        var olderPlaylistMovie = Entity(typeof(Movie), "/mnt/movies/Dune.mkv", dateCreated: new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var newerMovie = Entity(typeof(Movie), "/mnt/movies/Dune.mkv", dateCreated: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        using (var ctx = CreateDbContext())
        {
            ctx.Users.Add(new User("user2", "auth-provider", "reset-provider") { Id = secondUserId });
            ctx.BaseItems.AddRange(playlist, olderPlaylistMovie, newerMovie);
            ctx.LinkedChildren.Add(new LinkedChildEntity
            {
                ParentId = playlist.Id,
                ChildId = olderPlaylistMovie.Id,
                ChildType = Jellyfin.Database.Implementations.Entities.LinkedChildType.Manual,
                SortOrder = 0
            });
            ctx.UserData.AddRange(
                CreateUserData(olderPlaylistMovie.Id, "movie-dune-u1", played: true, positionTicks: 2_000_000, userId: _userId),
                CreateUserData(newerMovie.Id, "movie-dune-u2", played: false, positionTicks: 7_500_000, userId: secondUserId));
            await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await CreateMigration().PerformAsync(TestContext.Current.CancellationToken);

        using (var ctx = CreateDbContext())
        {
            AssertExists(ctx, olderPlaylistMovie.Id);
            AssertExists(ctx, newerMovie.Id);
            Assert.Single(ctx.LinkedChildren.Where(lc => lc.ParentId.Equals(playlist.Id) && lc.ChildId.Equals(olderPlaylistMovie.Id)));

            var user1Data = ctx.UserData.Single(u => u.ItemId.Equals(olderPlaylistMovie.Id) && u.UserId.Equals(_userId));
            Assert.True(user1Data.Played);
            Assert.Equal(2_000_000, user1Data.PlaybackPositionTicks);

            var user2Data = ctx.UserData.Single(u => u.ItemId.Equals(newerMovie.Id) && u.UserId.Equals(secondUserId));
            Assert.False(user2Data.Played);
            Assert.Equal(7_500_000, user2Data.PlaybackPositionTicks);
        }
    }

    [Fact]
    public async Task PerformAsync_PrimaryVersionIdReferenceWithoutLinkedChildren_PreservesReferencedAndPointingItems()
    {
        // Incoming PrimaryVersionId without a LinkedChildren row: older primary wins and unreferenced duplicate is deleted.
        var referencedPrimary = Entity(typeof(Movie), "/mnt/movies/MadMax - 1080p.mkv", dateCreated: new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var unreferencedDuplicate = Entity(typeof(Movie), "/mnt/movies/MadMax - 1080p.mkv", dateCreated: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var pointingAlternate = Entity(typeof(Movie), "/mnt/movies/MadMax - 4K.mkv", ownerId: referencedPrimary.Id, primaryVersionId: referencedPrimary.Id);

        // Outgoing PrimaryVersionId on a losing duplicate without a LinkedChildren row: guard skips deletion to protect both.
        var survivingPrimary = Entity(typeof(Movie), "/mnt/movies/Gravity - 1080p.mkv");
        var olderWatchedMovie = Entity(typeof(Movie), "/mnt/movies/Gravity - 4K.mkv", dateCreated: new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var newerPointingMovie = Entity(typeof(Movie), "/mnt/movies/Gravity - 4K.mkv", primaryVersionId: survivingPrimary.Id, dateCreated: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.AddRange(
                referencedPrimary,
                unreferencedDuplicate,
                pointingAlternate,
                survivingPrimary,
                olderWatchedMovie,
                newerPointingMovie);
            ctx.UserData.Add(CreateUserData(olderWatchedMovie.Id, "movie-gravity-4k", played: true, positionTicks: 3_000_000));
            await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await CreateMigration().PerformAsync(TestContext.Current.CancellationToken);

        using (var ctx = CreateDbContext())
        {
            AssertExists(ctx, referencedPrimary.Id);
            AssertDeleted(ctx, unreferencedDuplicate.Id);
            var survivingAlt = ctx.BaseItems.Single(b => b.Id.Equals(pointingAlternate.Id));
            Assert.Null(survivingAlt.OwnerId);
            Assert.Equal(referencedPrimary.Id, survivingAlt.PrimaryVersionId);

            AssertExists(ctx, olderWatchedMovie.Id);
            AssertExists(ctx, newerPointingMovie.Id);
            Assert.Equal(survivingPrimary.Id, ctx.BaseItems.Single(b => b.Id.Equals(newerPointingMovie.Id)).PrimaryVersionId);
            var userData = ctx.UserData.Single(u => u.ItemId.Equals(olderWatchedMovie.Id));
            Assert.True(userData.Played);
            Assert.Equal(3_000_000, userData.PlaybackPositionTicks);
        }
    }

    [Fact]
    public async Task PerformAsync_LosingDuplicateWithValidOwnerId_SkipsWithoutDeletingExtra()
    {
        var ownerMovie = Entity(typeof(Movie), "/mnt/movies/MainFeature.mkv");
        var olderWatchedMovie = Entity(typeof(Movie), "/mnt/movies/SharedExtra.mkv", dateCreated: new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var newerOwnedExtra = Entity(
            typeof(Video),
            "/mnt/movies/SharedExtra.mkv",
            ownerId: ownerMovie.Id,
            extraType: BaseItemExtraType.Trailer,
            dateCreated: new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        using (var ctx = CreateDbContext())
        {
            ctx.BaseItems.AddRange(ownerMovie, olderWatchedMovie, newerOwnedExtra);
            ctx.UserData.Add(CreateUserData(olderWatchedMovie.Id, "movie-shared-extra", played: true, positionTicks: 1_200_000));
            await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await CreateMigration().PerformAsync(TestContext.Current.CancellationToken);

        using (var ctx = CreateDbContext())
        {
            AssertExists(ctx, ownerMovie.Id);
            AssertExists(ctx, olderWatchedMovie.Id);
            AssertExists(ctx, newerOwnedExtra.Id);
            Assert.Equal(ownerMovie.Id, ctx.BaseItems.Single(b => b.Id.Equals(newerOwnedExtra.Id)).OwnerId);
            var userData = ctx.UserData.Single(u => u.ItemId.Equals(olderWatchedMovie.Id));
            Assert.True(userData.Played);
            Assert.Equal(1_200_000, userData.PlaybackPositionTicks);
        }
    }

    private static BaseItemEntity Entity(
        Type type,
        string? path,
        Guid? parentId = null,
        Guid? ownerId = null,
        BaseItemExtraType? extraType = null,
        DateTime? dateCreated = null,
        Guid? primaryVersionId = null)
    {
        return new BaseItemEntity
        {
            Id = Guid.NewGuid(),
            Type = type.FullName!,
            Path = path,
            ParentId = parentId,
            OwnerId = ownerId,
            ExtraType = extraType,
            DateCreated = dateCreated ?? new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc),
            PrimaryVersionId = primaryVersionId
        };
    }

    private static AncestorId Ancestor(BaseItemEntity parent, BaseItemEntity child)
    {
        return new AncestorId
        {
            ParentItemId = parent.Id,
            ItemId = child.Id,
            ParentItem = parent,
            Item = child
        };
    }

    private static void AssertExists(JellyfinDbContext ctx, Guid id)
    {
        Assert.True(ctx.BaseItems.Any(b => b.Id.Equals(id)), $"Expected BaseItem {id} to be preserved.");
    }

    private static void AssertDeleted(JellyfinDbContext ctx, Guid id)
    {
        Assert.False(ctx.BaseItems.Any(b => b.Id.Equals(id)), $"Expected BaseItem {id} to be deleted.");
    }

    private UserData CreateUserData(Guid itemId, string key, bool played, long positionTicks, Guid? userId = null)
    {
        return new UserData
        {
            ItemId = itemId,
            Item = null,
            UserId = userId ?? _userId,
            User = null,
            CustomDataKey = key,
            Played = played,
            PlaybackPositionTicks = positionTicks,
            PlayCount = played ? 1 : 0,
            LastPlayedDate = played ? new DateTime(2026, 1, 10, 0, 0, 0, DateTimeKind.Utc) : null
        };
    }

    private JellyfinDbContext CreateDbContext() => new(
        _dbOptions,
        NullLogger<JellyfinDbContext>.Instance,
        new SqliteDatabaseProvider(new Mock<IApplicationPaths>().Object, NullLogger<SqliteDatabaseProvider>.Instance),
        new NoLockBehavior(NullLogger<NoLockBehavior>.Instance));

    private FixIncorrectOwnerIdRelationships CreateMigration(List<VirtualFolderInfo>? virtualFolders = null)
    {
        var factory = new Mock<IDbContextFactory<JellyfinDbContext>>();
        factory.Setup(f => f.CreateDbContext()).Returns(CreateDbContext);
        factory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(CreateDbContext);

        var libraryManager = new Mock<ILibraryManager>();
        libraryManager.Setup(m => m.GetVirtualFolders(false)).Returns(virtualFolders ?? []);

        var appHost = new Mock<IServerApplicationHost>();
        appHost.Setup(h => h.ExpandVirtualPath(It.IsAny<string>()))
            .Returns((string path) => path
                .Replace("%AppDataPath%", "/config/data", StringComparison.OrdinalIgnoreCase)
                .Replace("%MetadataPath%", "/config/metadata", StringComparison.OrdinalIgnoreCase));

        var persistenceService = new ItemPersistenceService(
            factory.Object,
            appHost.Object,
            NullLogger<ItemPersistenceService>.Instance);

        return new FixIncorrectOwnerIdRelationships(
            new StartupLogger<FixIncorrectOwnerIdRelationships>(NullLogger<FixIncorrectOwnerIdRelationships>.Instance),
            factory.Object,
            libraryManager.Object,
            persistenceService,
            appHost.Object);
    }
}
