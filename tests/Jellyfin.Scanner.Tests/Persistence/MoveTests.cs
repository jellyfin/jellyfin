using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Persistence;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Persistence;

[Collection(ServerHostTests.Name)]
public class MoveTests
{
    private const string OldPath = "Alien (1979)/Alien (1979).mkv";
    private const string NewPath = "Scifi/Alien (1979)/Alien (1979).mkv";

    [Fact]
    public async Task MovedFile_KeepsIdDateAndUserData()
    {
        await using var host = await CreateAsync(OldPath);
        var before = host.GetItem<Movie>(OldPath);
        before.DateCreated = new DateTime(2015, 5, 5, 0, 0, 0, DateTimeKind.Utc);
        before.CustomRating = "XXX";
        host.Save(before);
        await host.SetPlayedAsync(before);

        host.Move("Alien (1979)", "Scifi/Alien (1979)");
        var result = (await host.ScanAsync())[0];

        var after = host.GetItem<Movie>(NewPath);
        Assert.Equal(2, host.GetItems().Count);
        Assert.Equal(host.GetPath(NewPath), after.Path);
        Assert.Equal((before.Id, before.DateCreated, "XXX"), (after.Id, after.DateCreated, after.CustomRating));
        Assert.True(host.IsPlayed(after));
        Assert.Equal((2, PersistenceOperationKind.Insert), (result.Plan.Operations.Count, result.Plan.Operations[0].Kind));
        var operation = result.Plan.Operations[1];
        Assert.Equal((PersistenceOperationKind.Move, host.GetPath(OldPath)), (operation.Kind, operation.PreviousPath));
        Assert.Equal([before.Id], result.Moved);
        Assert.Empty(result.Plan.FollowUpJobs);
        Assert.Equal(["Added Scifi", $"Updated {NewPath}"], host.Events);
    }

    [Fact]
    public async Task RenamedFile_KeepsIdAndUserData()
    {
        await using var host = await CreateAsync(OldPath);
        var before = host.GetItem<Movie>(OldPath);
        await host.SetPlayedAsync(before);

        host.Move(OldPath, "Alien (1979)/Alien - Director (1979).mkv");
        await host.ScanAsync();

        var after = Assert.Single(host.GetItems());
        Assert.Equal(before.Id, after.Id);
        Assert.Equal(host.GetPath("Alien (1979)/Alien - Director (1979).mkv"), after.Path);
        Assert.True(host.IsPlayed(after));
    }

    [Fact]
    public async Task OtherFileOfSameMovie_KeepsIdAndDropsOldData()
    {
        var externalData = new Mock<IExternalDataManager>();
        var library = new FixtureLibrary("Movies", CollectionType.movies, OldPath);
        library.SetMetadata(OldPath, SetAlien);
        library.SetMetadata("Alien (1979) 4K/Alien Remastered.mkv", SetAlien);
        await using var host = await PersistenceHost.CreateAsync(library, s => Replace(s, externalData.Object));
        await host.ScanAsync();
        var before = host.GetItem<Movie>(OldPath);
        await host.SetPlayedAsync(before);

        host.Remove("Alien (1979)");
        host.AddFile("Alien (1979) 4K/Alien Remastered.mkv", 99999);
        var result = (await host.ScanAsync())[0];

        var after = Assert.Single(host.GetItems());
        Assert.Equal(before.Id, after.Id);
        Assert.Equal(99999, after.Size);
        Assert.True(host.IsPlayed(after));
        externalData.Verify(m => m.DeleteExternalItemDataAsync(It.Is<BaseItem>(i => i.Id.Equals(before.Id)), It.IsAny<CancellationToken>()), Times.Once);
        Assert.Contains(result.Plan.FollowUpJobs, j => j.ItemId.Equals(before.Id) && j.JobType == PostProcessingJobTypes.Trickplay);
    }

    [Fact]
    public async Task DifferentFile_IsNotAMove()
    {
        await using var host = await CreateAsync(OldPath);
        var before = host.GetItem<Movie>(OldPath);
        await host.SetPlayedAsync(before);

        host.Remove("Alien (1979)");
        host.FileSystem.AddFile(host.GetPath("Brazil (1985)/Brazil (1985).mkv"), 1024, DateTime.UtcNow);
        var result = (await host.ScanAsync())[0];

        var after = Assert.Single(host.GetItems());
        Assert.NotEqual(before.Id, after.Id);
        Assert.False(host.IsPlayed(after));
        Assert.Equal([PersistenceOperationKind.Insert, PersistenceOperationKind.Delete], result.Plan.Operations.Select(o => o.Kind));
    }

    [Fact]
    public async Task EmptyFileWithSameName_IsNotAMove()
    {
        await using var host = await CreateAsync("Keep (1999)/Keep (1999).mkv");
        host.AddFile("Old Film (2000)/movie.mkv", 0);
        await host.ScanAsync();
        var before = host.GetItem<Movie>("Old Film (2000)/movie.mkv");
        await host.SetPlayedAsync(before);

        host.Remove("Old Film (2000)");
        host.AddFile("Other Film (2011)/movie.mkv", 0);
        var result = (await host.ScanAsync())[0];

        var after = host.GetItem<Movie>("Other Film (2011)/movie.mkv");
        Assert.NotEqual(before.Id, after.Id);
        Assert.False(host.IsPlayed(after));
        Assert.Empty(result.Moved);
        Assert.Equal(2, host.GetItems().Count);
    }

    [Fact]
    public async Task ReidentifiedFile_KeepsIdAndUserData()
    {
        var library = new FixtureLibrary("Movies", CollectionType.movies, OldPath);
        library.SetMetadata(OldPath, SetAlien);
        await using var host = await PersistenceHost.CreateAsync(library);
        await host.ScanAsync();
        var before = host.GetItem<Movie>(OldPath);
        await host.SetPlayedAsync(before);

        library.SetMetadata(OldPath, i =>
        {
            i.Name = "Aliens";
            i.SetProviderId(MetadataProvider.Tmdb, "679");
        });
        host.FileSystem.AddFile(host.GetPath(OldPath), 2048, DateTime.UtcNow);
        await host.ScanAsync();

        var after = Assert.Single(host.GetItems());
        Assert.Equal((before.Id, "Aliens", "679"), (after.Id, after.Name, after.GetProviderId(MetadataProvider.Tmdb)));
        Assert.True(host.IsPlayed(after));
    }

    [Fact]
    public async Task DeletedMovie_ThatComesBack_GetsItsUserDataBack()
    {
        var library = new FixtureLibrary("Movies", CollectionType.movies, OldPath + "\nOther (2000)/Other (2000).mkv");
        library.SetMetadata(OldPath, SetAlien);
        library.SetMetadata("Classics/Alien.mkv", SetAlien);
        await using var host = await PersistenceHost.CreateAsync(library);
        await host.ScanAsync();
        await host.SetPlayedAsync(host.GetItem<Movie>(OldPath));

        host.Remove("Alien (1979)");
        await host.ScanAsync();
        Assert.Single(host.GetItems());
        host.AddFile("Classics/Alien.mkv", 5555);
        await host.ScanAsync();

        Assert.True(host.IsPlayed(host.GetItem<Movie>("Classics/Alien.mkv")));
    }

    [Fact]
    public async Task LockedItem_KeepsWhatWasEdited()
    {
        var library = new FixtureLibrary("Movies", CollectionType.movies, OldPath);
        await using var host = await PersistenceHost.CreateAsync(library);
        await host.ScanAsync();
        var before = host.GetItem<Movie>(OldPath);
        before.Name = "My Alien";
        before.Overview = "Edited";
        before.LockedFields = [MetadataField.Name];
        host.Save(before);

        host.Move("Alien (1979)", "Scifi/Alien (1979)");
        await host.ScanAsync();

        var after = host.GetItem<Movie>(NewPath);
        Assert.Equal((before.Id, "My Alien", "Edited", host.GetPath(NewPath)), (after.Id, after.Name, after.Overview, after.Path));
        Assert.Equal([MetadataField.Name], after.LockedFields);
    }

    // A full scan has the moved file in the same plan.
    [Theory]
    [InlineData(ScanMode.Incremental)]
    [InlineData(ScanMode.Full)]
    public async Task NewFileInOldPlace_GetsOwnId(ScanMode mode)
    {
        await using var host = await CreateAsync(OldPath);
        var moved = host.GetItem<Movie>(OldPath);
        host.Move("Alien (1979)", "Scifi/Alien (1979)");
        await host.ScanAsync();

        host.FileSystem.AddFile(host.GetPath(OldPath), 4444, DateTime.UtcNow);
        await host.ScanAsync(mode);

        Assert.Equal(moved.Id, host.GetItem<Movie>(NewPath).Id);
        Assert.NotEqual(moved.Id, host.GetItem<Movie>(OldPath).Id);
    }

    [Theory]
    [InlineData(ScanMode.Incremental, false)]
    [InlineData(ScanMode.Incremental, true)]
    [InlineData(ScanMode.Full, false)]
    public async Task NewSeriesInOldPlace_GetsOwnIds(ScanMode mode, bool hasMovedOneNewEpisode)
    {
        const string Episode = "Show/Season 1/Show S01E01.mkv";
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Tv", CollectionType.tvshows, Episode));
        host.AddFile(Episode, 1111);
        await host.ScanAsync();
        var ids = host.GetItems().Select(i => i.Id).Order().ToList();
        host.Move("Show", "The Show");
        await host.ScanAsync();

        host.AddFile(Episode, 2222);
        if (hasMovedOneNewEpisode)
        {
            host.AddFile("The Show/Season 1/Show S01E02.mkv", 3333);
        }

        await host.ScanAsync(mode);

        Assert.Equal(ids, new[] { "The Show", "The Show/Season 1", "The Show/Season 1/Show S01E01.mkv" }.Select(p => host.GetItems().Single(i => i.Path == host.GetPath(p)).Id).Order());
        Assert.Equal((2, 2), (host.GetItems().OfType<Series>().Count(), host.GetItems().OfType<Season>().Count()));
        AssertConsistent(host);
        var byId = host.GetItems().ToDictionary(i => i.Id);
        Assert.All(host.GetItems().OfType<Episode>(), e => Assert.StartsWith(byId[e.SeriesId].Path + Path.DirectorySeparatorChar, byId[e.SeasonId].Path, StringComparison.Ordinal));
        Assert.All(host.GetItems().OfType<Episode>(), e => Assert.StartsWith(byId[e.SeasonId].Path + Path.DirectorySeparatorChar, e.Path, StringComparison.Ordinal));
    }

    // Some metadata files have the ID of the series in every episode.
    [Fact]
    public async Task OtherEpisodeWithIdOfSeries_IsNotAMove()
    {
        const string First = "Show/Season 1/Show S01E01.mkv";
        const string Second = "Show/Season 1/Show S01E02.mkv";
        var library = new FixtureLibrary("Tv", CollectionType.tvshows, First);
        library.SetMetadata(First, i => i.SetProviderId(MetadataProvider.Imdb, "tt0000001"));
        library.SetMetadata(Second, i => i.SetProviderId(MetadataProvider.Imdb, "tt0000001"));
        await using var host = await PersistenceHost.CreateAsync(library);
        host.AddFile(First, 1111);
        await host.ScanAsync();
        var first = host.GetItem<Episode>(First);
        await host.SetPlayedAsync(first);

        host.Remove(First);
        host.AddFile(Second, 2222);
        await host.ScanAsync();

        var second = host.GetItem<Episode>(Second);
        Assert.NotEqual(first.Id, second.Id);
        Assert.False(host.IsPlayed(second));
    }

    [Fact]
    public async Task OtherFileOfSameEpisode_KeepsId()
    {
        const string Old = "Show/Season 1/Show S01E01.mkv";
        const string New = "Show/Season 1/Show S01E01 1080p.mkv";
        var library = new FixtureLibrary("Tv", CollectionType.tvshows, Old);
        library.SetMetadata(Old, i => i.SetProviderId(MetadataProvider.Tvdb, "11"));
        library.SetMetadata(New, i => i.SetProviderId(MetadataProvider.Tvdb, "11"));
        await using var host = await PersistenceHost.CreateAsync(library);
        host.AddFile(Old, 1111);
        await host.ScanAsync();
        var before = host.GetItem<Episode>(Old);

        host.Remove(Old);
        host.AddFile(New, 2222);
        await host.ScanAsync();

        Assert.Equal(before.Id, host.GetItem<Episode>(New).Id);
    }

    [Fact]
    public async Task FileOfOtherType_ReplacesItem()
    {
        var library = new FixtureLibrary("Movies", CollectionType.movies, OldPath);
        await using var host = await PersistenceHost.CreateAsync(library);
        await host.ScanAsync();
        var movie = host.GetItem<Movie>(OldPath);
        var playlist = new BoxSet { Id = Guid.NewGuid(), Name = "List", LinkedChildren = [new LinkedChild { ItemId = movie.Id, Type = LinkedChildType.Manual }] };

        // As if the library had been one of home videos.
        var video = new Video
        {
            Id = host.LibraryManager.GetNewItemId(movie.Path, typeof(Video)),
            Name = "Alien",
            Path = movie.Path,
            ParentId = movie.ParentId,
            Size = movie.Size,
            DateModified = movie.DateModified,
            DateCreated = new DateTime(2015, 5, 5, 0, 0, 0, DateTimeKind.Utc)
        };
        host.Save(video, playlist);
        host.GetService<MediaBrowser.Controller.Persistence.IItemPersistenceService>().DeleteItem([movie.Id]);
        playlist.LinkedChildren = [new LinkedChild { ItemId = video.Id, Type = LinkedChildType.Manual }];
        host.Save(playlist);
        await host.SetPlayedAsync(video);

        await host.ScanAsync(ScanMode.Full);

        var after = host.GetItem<Movie>(OldPath);
        Assert.Equal((movie.Id, video.DateCreated), (after.Id, after.DateCreated));
        Assert.True(host.IsPlayed(after));
        Assert.Equal(after.Id, Assert.Single(host.GetItems().OfType<BoxSet>().Single().LinkedChildren).ItemId);
    }

    [Fact]
    public async Task SeriesWithoutIds_FollowsItsEpisodes()
    {
        var library = new FixtureLibrary("Tv", CollectionType.tvshows, "Show/Season 1/Show S01E01.mkv\nShow/Season 1/Show S01E02.mkv\nShow/Season 2/Show S02E01.mkv");
        await using var host = await PersistenceHost.CreateAsync(library);
        GiveEpisodesOwnSize(host);
        await host.ScanAsync();
        var ids = host.GetItems().Select(i => i.Id).Order().ToList();

        host.Move("Show", "The Show");
        await host.ScanAsync();

        Assert.Equal(ids, host.GetItems().Select(i => i.Id).Order());
        AssertConsistent(host);
        Assert.Equal("The Show", host.GetItems().OfType<Series>().Single().Name);
        Assert.Single(await host.ScanAsync(), r => r.Plan.IsEmpty);
    }

    [Fact]
    public async Task SeriesWithIds_IsMovedWithSeasons()
    {
        var library = new FixtureLibrary("Tv", CollectionType.tvshows, "Show/Season 1/Show S01E01.mkv");
        library.SetMetadata("Show", i => i.SetProviderId(MetadataProvider.Tvdb, "1"));
        library.SetMetadata("The Show", i => i.SetProviderId(MetadataProvider.Tvdb, "1"));
        await using var host = await PersistenceHost.CreateAsync(library);
        await host.ScanAsync();
        var series = host.GetItem<Series>("Show");
        var season = host.GetItem<Season>("Show/Season 1");

        // Other files, so only the IDs tell.
        host.Remove("Show");
        host.FileSystem.AddFile(host.GetPath("The Show/Season 1/New S01E01.mkv"), 7777, DateTime.UtcNow);
        await host.ScanAsync();

        Assert.Equal(series.Id, host.GetItem<Series>("The Show").Id);
        Assert.Equal(season.Id, host.GetItem<Season>("The Show/Season 1").Id);
        Assert.Equal(3, host.GetItems().Count);
        AssertConsistent(host);
    }

    /// <summary>
    /// A season without a folder and a missing episode have no path that changes, but what they lie in does. If they kept a folder
    /// that is gone as one of their ancestors, they would be deleted with it, and the season would take its episodes along.
    /// </summary>
    /// <param name="source">The folder that is moved.</param>
    /// <param name="target">The folder it becomes.</param>
    /// <param name="episodes">The folder of the episodes in it.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData("Shows/Show", "Show", "")]
    [InlineData("Shows/Show", "Series/Show", "")]
    [InlineData("Shows/Show", "Show", "Season 1/")]
    [InlineData("Shows/Show [tvdbid-1]", "Show [tvdbid-1]", "")]
    [InlineData("Media/Shows", "Video/Shows", "Show/")]
    [InlineData("Media/Shows", "Shows", "Show/")]
    [InlineData("Media/Downloads", "Video/Downloads", "")]
    [InlineData("Media/Downloads", "Downloads", "")]
    public async Task MovedSeries_KeepsWhatHasNoPath(string source, string target, string episodes)
    {
        string[] others = ["Series/Fargo/Fargo S01E01.mkv", "Series/Fargo/Fargo S01E02.mkv"];
        string[] files = [episodes + "Show S01E01.mkv", episodes + "Show S01E02.mkv", episodes + "Show S01E03.mkv"];
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Library", null, string.Join('\n', others)));
        for (var i = 0; i < files.Length; i++)
        {
            host.AddFile($"{source}/{files[i]}", 1000 + i);
        }

        await host.ScanAsync();
        var season = Assert.Single(host.GetItems().OfType<Season>(), s => s.SeriesName != "Fargo");
        host.Save(new Episode
        {
            Id = Guid.NewGuid(),
            Name = "Missing",
            IsVirtualItem = true,
            ParentId = season.Id,
            SeasonId = season.Id,
            SeasonName = season.Name,
            SeriesId = season.SeriesId,
            SeriesName = season.SeriesName,
            SeriesPresentationUniqueKey = season.SeriesPresentationUniqueKey,
            IndexNumber = 4,
            ParentIndexNumber = 1
        });
        var ids = GetIds();
        Assert.Equal(10, ids.Count);

        host.Move(source, target);
        host.Remove(source.Split('/')[0]);
        await host.ScanAsync();

        Assert.Equal(ids, GetIds());
        Assert.All(files, f => host.GetItem<Episode>($"{target}/{f}"));
        AssertConsistent(host);
        Assert.Single(await host.ScanAsync(), r => r.Plan.IsEmpty);

        // Plain folders can be other ones than before.
        List<Guid> GetIds() => host.GetItems().Where(i => i is IHasSeries or Series).Select(i => i.Id).Order().ToList();
    }

    [Fact]
    public async Task SeriesThatLosesItsFolder_KeepsItsEpisodes()
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Library", null, "Shows/Show/Show S01E01.mkv\nMovie (2000)/Movie (2000).mkv"));
        await host.ScanAsync();
        var episode = host.GetItem<Episode>("Shows/Show/Show S01E01.mkv");

        host.Move("Shows/Show/Show S01E01.mkv", "Show S01E01.mkv");
        host.Remove("Shows");
        await host.ScanAsync();

        Assert.Equal(episode.Id, host.GetItem<Episode>("Show S01E01.mkv").Id);
        AssertConsistent(host);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TwoFoldersOfSameSeries_AreOneSeries(bool inOneScan)
    {
        var library = new FixtureLibrary("Tv", CollectionType.tvshows, "Show/Season 1/Show S01E01.mkv");
        library.SetMetadata("Show", i => i.SetProviderId(MetadataProvider.Tvdb, "1"));
        library.SetMetadata("Show (2020)", i => i.SetProviderId(MetadataProvider.Tvdb, "1"));
        await using var host = await PersistenceHost.CreateAsync(library);
        if (!inOneScan)
        {
            await host.ScanAsync();
        }

        host.AddFile("Show (2020)/Season 1/Show S01E02.mkv", 2222);
        host.AddFile("Show (2020)/Season 2/Show S02E01.mkv", 3333);
        await host.ScanAsync();

        var series = Assert.Single(host.GetItems().OfType<Series>());
        Assert.Equal(host.GetPath("Show"), series.Path);
        Assert.Equal([1, 2], host.GetItems().OfType<Season>().Select(s => s.IndexNumber).Order());
        Assert.Equal(3, host.GetItems().OfType<Episode>().Count());
        AssertConsistent(host);
        Assert.Single(await host.ScanAsync(), r => r.Plan.IsEmpty);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TwoFoldersOfSameSeries_OrderDoesNotMatter(bool isReversed)
    {
        var library = new FixtureLibrary("Tv", CollectionType.tvshows, "Show/Season 1/Show S01E01.mkv\nShow (2020)/Season 1/Show S01E02.mkv");
        library.SetMetadata("Show", i => i.SetProviderId(MetadataProvider.Tvdb, "1"));
        library.SetMetadata("Show (2020)", i => i.SetProviderId(MetadataProvider.Tvdb, "1"));
        await using var host = await PersistenceHost.CreateAsync(library);
        var (input, request) = await host.CreateInputAsync();
        var containers = input.Containers.OrderBy(c => c.Item is Season).ThenBy(c => c.Item.Path, StringComparer.Ordinal).ToList();
        input = input with { Containers = isReversed ? containers.OrderBy(c => c.Item is Season).ThenByDescending(c => c.Item.Path, StringComparer.Ordinal).ToList() : containers };

        Assert.True((await host.GetService<PersistenceRunner>().RunAsync(input, request, host.CreateScope(), CancellationToken.None)).Committed);

        Assert.Equal((host.GetPath("Show"), host.GetPath("Show/Season 1")), (host.GetItems().OfType<Series>().Single().Path, host.GetItems().OfType<Season>().Single().Path));
        Assert.Equal(2, host.GetItems().OfType<Episode>().Count());
        AssertConsistent(host);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SeriesOnOtherDrive_IsOnlyMovedIfTheDriveIsConnected(bool isConnected)
    {
        var library = new FixtureLibrary("Tv", CollectionType.tvshows, "Show/Show S01E01.mkv");
        library.SetMetadata("Show", i => i.SetProviderId(MetadataProvider.Tvdb, "1"));
        library.SetMetadata("New", i => i.SetProviderId(MetadataProvider.Tvdb, "1"));
        await using var host = await PersistenceHost.CreateAsync(library);
        await host.ScanAsync();
        var series = host.GetItem<Series>("Show");
        var drive = Path.GetFullPath("/drive");
        series.Path = Path.Combine(drive, "Show");
        host.Save(series);
        var folder = Assert.IsType<CollectionFolder>(host.LibraryManager.GetItemById(host.LibraryId));
        folder.PhysicalLocationsList = [.. folder.PhysicalLocationsList, drive];
        if (isConnected)
        {
            host.FileSystem.AddFile(Path.Combine(drive, "Other", "Other S01E01.mkv"));
        }
        else
        {
            host.FileSystem.AddDirectory(drive);
        }

        host.AddFile("New/New S01E02.mkv", 5555);
        var (input, request) = await host.CreateInputAsync();
        Assert.True((await host.GetService<PersistenceRunner>().RunAsync(input with { RemovedFiles = [] }, request, host.CreateScope(), CancellationToken.None)).Committed);

        Assert.Equal(isConnected ? host.GetPath("New") : Path.Combine(drive, "Show"), Assert.Single(host.GetItems(), i => i.Id.Equals(series.Id)).Path);
    }

    internal static void AssertConsistent(PersistenceHost host)
    {
        var items = host.GetItems();
        var root = host.LibraryManager.FindByPath(host.GetPath(string.Empty).TrimEnd('/'), true)!;
        var series = items.OfType<Series>().ToDictionary(s => s.Id);
        var ids = items.Select(i => i.Id).Append(root.Id).ToHashSet();
        Assert.All(items.Where(i => i.OwnerId.Equals(Guid.Empty)), i => Assert.Contains(i.ParentId, ids));
        Assert.All(items.OfType<Season>(), s =>
        {
            Assert.Equal((series[s.SeriesId].Name, s.ParentId), (s.SeriesName, s.SeriesId));
            Assert.Equal(series[s.SeriesId].PresentationUniqueKey, s.SeriesPresentationUniqueKey);
            Assert.StartsWith(s.SeriesPresentationUniqueKey!, s.PresentationUniqueKey, StringComparison.Ordinal);
        });
        Assert.All(items.OfType<Episode>(), e =>
        {
            Assert.Equal((series[e.SeriesId].Name, series[e.SeriesId].PresentationUniqueKey), (e.SeriesName, e.SeriesPresentationUniqueKey));
            Assert.Equal(e.ParentIndexNumber, items.OfType<Season>().Single(s => s.Id.Equals(e.SeasonId)).IndexNumber);
        });

        using var context = host.CreateDbContext();
        Assert.All(items.Where(i => i.OwnerId.Equals(Guid.Empty)), i =>
        {
            var ancestors = context.AncestorIds.Where(a => a.ItemId.Equals(i.Id)).Select(a => a.ParentItemId).ToList();
            Assert.Contains(host.LibraryId, ancestors);
            Assert.Contains(i.ParentId, ancestors);
            Assert.All(ancestors.Where(a => !a.Equals(host.LibraryId)), a => Assert.NotNull(host.LibraryManager.GetItemById(a)));
        });
    }

    private static void GiveEpisodesOwnSize(PersistenceHost host)
    {
        host.AddFile("Show/Season 1/Show S01E01.mkv", 1111);
        host.AddFile("Show/Season 1/Show S01E02.mkv", 2222);
        host.AddFile("Show/Season 2/Show S02E01.mkv", 3333);
    }

    private static void SetAlien(BaseItem item) => item.SetProviderId(MetadataProvider.Tmdb, "348");

    private static void Replace<T>(Microsoft.Extensions.DependencyInjection.IServiceCollection services, T service)
        where T : class
        => services.Add(new Microsoft.Extensions.DependencyInjection.ServiceDescriptor(typeof(T), service));

    private static async Task<PersistenceHost> CreateAsync(string files)
    {
        var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, files));
        await host.ScanAsync();
        return host;
    }
}
