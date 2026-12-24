using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Server.Implementations.Item;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;
using LinkedChildType = MediaBrowser.Controller.Entities.LinkedChildType;

namespace Jellyfin.Server.Implementations.Tests.Item;

/// <summary>
/// The parts of the repository that the scanner uses.
/// </summary>
public sealed class BaseItemRepositoryPlanTests : SqliteDbTestFixture
{
    private static readonly CommandCounter _counter = new();

    private readonly ILibraryManager? _previousLibraryManager = BaseItem.LibraryManager;
    private readonly IServerConfigurationManager? _previousConfigurationManager = BaseItem.ConfigurationManager;
    private readonly IRecordingsManager? _previousRecordingsManager = Video.RecordingsManager;
    private readonly Guid _userId = Guid.NewGuid();
    private readonly CollectionFolder _library = new() { Id = Guid.NewGuid(), Name = "Library", Path = "/config/library", Tags = ["LibraryTag"] };
    private readonly Folder _root = new() { Id = Guid.NewGuid(), Name = "Movies", Path = GetPath("/media/movies") };
    private readonly BaseItemRepository _repository;

    public BaseItemRepositoryPlanTests()
        : base(_counter)
    {
        // BaseItem resolves these through process-wide statics; restored in Dispose.
        var libraryManager = new Mock<ILibraryManager>();
        libraryManager.Setup(l => l.GetCollectionFolders(It.IsAny<BaseItem>())).Returns([]);
        BaseItem.LibraryManager = libraryManager.Object;
        var (dataPath, metadataPath) = (GetPath("/config"), GetPath("/config/metadata"));
        var configurationManager = Mock.Of<IServerConfigurationManager>(c => c.Configuration == new ServerConfiguration()
            && c.ApplicationPaths.DataPath == dataPath
            && c.ApplicationPaths.InternalMetadataPath == metadataPath);
        BaseItem.ConfigurationManager = configurationManager;
        Video.RecordingsManager = Mock.Of<IRecordingsManager>();

        // The data folder of the server is stored as a placeholder. Only the tests that look for folders need the separator of the system.
        var appHost = new Mock<IServerApplicationHost>();
        appHost.Setup(h => h.ReverseVirtualPath(It.IsAny<string>())).Returns((string p) => p?.Replace("/config/", "%Data%/", StringComparison.Ordinal).Replace(@"\config\", @"%Data%\", StringComparison.Ordinal)!);
        appHost.Setup(h => h.ExpandVirtualPath(It.IsAny<string>())).Returns((string p) => p?.Replace("%Data%/", "/config/", StringComparison.Ordinal).Replace(@"%Data%\", @"\config\", StringComparison.Ordinal)!);
        _repository = new BaseItemRepository(
            CreateDbContextFactory(),
            appHost.Object,
            new ItemTypeLookup(),
            configurationManager,
            Mock.Of<ILocalizationManager>(),
            NullLogger<BaseItemRepository>.Instance);

        using var context = CreateDbContext();
        context.Users.Add(new User("user", "provider", "provider") { Id = _userId });
        context.BaseItems.Add(BaseItemMapper.Map(_library, appHost.Object));
        var root = BaseItemMapper.Map(_root, appHost.Object);
        root.TopParentId = _root.Id;
        context.BaseItems.Add(root);
        context.SaveChanges();
    }

    [Fact]
    public async Task Insert_FillsAllTables()
    {
        var series = new Series { Id = Guid.NewGuid(), Name = "Show", Path = "/media/movies/Show", ParentId = _root.Id, Tags = ["ShowTag"] };
        var episode = new Episode
        {
            Id = Guid.NewGuid(),
            Name = "Pilot",
            Path = "/media/movies/Show/1.mkv",
            ParentId = series.Id,
            Genres = ["Drama"],
            Studios = ["Studio"],
            LockedFields = [MetadataField.Name],
            ImageInfos = [new ItemImageInfo { Path = "/config/a.jpg", Type = ImageType.Primary }]
        };
        episode.SetProviderId(MetadataProvider.Tvdb, "1");

        await ApplyAsync(Save(series), Save(episode, CreateSource(episode, "Actor")));

        using var context = CreateDbContext();
        var stored = context.BaseItems
            .Include(e => e.Provider).Include(e => e.Images).Include(e => e.LockedFields)
            .Single(e => e.Id.Equals(episode.Id));
        Assert.Equal(("Pilot", _root.Id, series.Id), (stored.Name, stored.TopParentId, stored.ParentId));
        Assert.Equal("1", Assert.Single(stored.Provider!).ProviderValue);
        Assert.Single(stored.Images!);
        Assert.Single(stored.LockedFields!);
        Assert.Equal(new[] { _library.Id, _root.Id, series.Id }.Order(), context.AncestorIds.Where(a => a.ItemId.Equals(episode.Id)).Select(a => a.ParentItemId).ToList().Order());
        Assert.Equal(
            ["Genre Drama", "InheritedTags LibraryTag", "InheritedTags ShowTag", "Studios Studio"],
            context.ItemValuesMap.Where(m => m.ItemId.Equals(episode.Id)).Select(m => m.ItemValue).ToList().Select(v => $"{v.Type} {v.Value}").Order(StringComparer.Ordinal));
        Assert.Equal("h264", context.MediaStreamInfos.Single(s => s.ItemId.Equals(episode.Id)).Codec);
        Assert.Equal("Intro", context.Chapters.Single(c => c.ItemId.Equals(episode.Id)).Name);
        Assert.Equal("font.ttf", context.AttachmentStreamInfos.Single(a => a.ItemId.Equals(episode.Id)).Filename);
        Assert.Equal("Actor", context.PeopleBaseItemMap.Where(p => p.ItemId.Equals(episode.Id)).Select(p => p.People.Name).Single());
    }

    [Fact]
    public async Task Update_ReplacesWhatIsStored()
    {
        var movie = CreateMovie("a");
        movie.Genres = ["Drama", "Old"];
        await ApplyAsync(Save(movie, CreateSource(movie, "Old")));

        var changed = CreateMovie("b", movie.Id);
        changed.Genres = ["Drama", "New"];
        await ApplyAsync(Save(changed, CreateSource(changed, "New") with { WasProbed = false, MediaStreams = [] }));

        using var context = CreateDbContext();
        Assert.Equal(GetPath("/media/movies/b.mkv"), context.BaseItems.Single(e => e.Id.Equals(movie.Id)).Path);
        Assert.Equal(["Drama", "New"], context.ItemValues.Where(v => v.Type == ItemValueType.Genre).Select(v => v.Value).ToList().Order());
        Assert.Equal("New", context.PeopleBaseItemMap.Select(p => p.People.Name).Single());

        // The file was not probed, so what is known about it stays.
        Assert.Single(context.MediaStreamInfos);

        await ApplyAsync(Save(changed, CreateSource(changed, "New") with { MediaStreams = [], Chapters = [], Attachments = [] }));
        Assert.Empty(context.MediaStreamInfos.ToList());
        Assert.Empty(context.Chapters.ToList());
        Assert.Empty(context.AttachmentStreamInfos.ToList());
    }

    [Fact]
    public async Task Failure_RollsBackThatPlanOnly()
    {
        var first = CreateMovie("a");
        var second = CreateMovie("b");
        var third = CreateMovie("c");
        await ApplyAsync(Save(first));
        await using (var context = CreateDbContext())
        {
            await context.Database.ExecuteSqlRawAsync("CREATE TRIGGER Fail BEFORE INSERT ON PeopleBaseItemMap BEGIN SELECT RAISE(ABORT, 'Broken'); END", TestContext.Current.CancellationToken);
        }

        await Assert.ThrowsAsync<DbUpdateException>(() => ApplyAsync(Save(second, CreateSource(second, "Actor")), Delete(first)));
        await ApplyAsync(Save(third));

        using var result = CreateDbContext();
        Assert.Equal(new[] { first.Id, third.Id }.Order(), result.BaseItems.Where(e => e.Path!.EndsWith(".mkv")).Select(e => e.Id).ToList().Order());
        Assert.Empty(result.MediaStreamInfos);
    }

    [Fact]
    public async Task Cancellation_RollsBack()
    {
        using var source = new CancellationTokenSource();
        _counter.Executing = command =>
        {
            if (command.Contains("INSERT INTO \"BaseItems\"", StringComparison.Ordinal))
            {
                source.Cancel();
            }
        };

        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _repository.ApplyPersistencePlanAsync(CreatePlan([Save(CreateMovie("a"))]), source.Token));
        }
        finally
        {
            _counter.Executing = null;
        }

        using var context = CreateDbContext();
        Assert.Empty(context.BaseItems.Where(e => e.Path!.EndsWith(".mkv")));
    }

    [Fact]
    public async Task Delete_GivesLinksAndUserDataToReplacement()
    {
        var old = CreateMovie("a");
        var other = CreateMovie("b");
        await ApplyAsync(Save(old), Save(other));
        var both = CreateBoxSet("Both", old, other);
        var one = CreateBoxSet("One", old);
        await ApplyAsync(Save(both), Save(one));
        AddUserData(old.Id, "old", 5);

        var replacement = CreateMovie("c");
        await ApplyAsync(Save(replacement, keys: "new"), Delete(old, replacement.Id));

        using var context = CreateDbContext();
        Assert.False(context.BaseItems.Any(e => e.Id.Equals(old.Id)));
        Assert.Equal([replacement.Id, other.Id], GetLinks(both.Id));
        Assert.Equal([replacement.Id], GetLinks(one.Id));
        var data = context.UserData.Single(u => u.ItemId.Equals(replacement.Id));
        Assert.Equal(("new", 5, _userId), (data.CustomDataKey, data.PlayCount, data.UserId));
        Assert.Equal("new", Assert.Single(replacement.UserData!).CustomDataKey);

        // A replacement that is in the same collection already is not added twice.
        await ApplyAsync(Delete(other, replacement.Id));
        Assert.Equal([replacement.Id], GetLinks(both.Id));
    }

    // Every letter is a movie, and a is replaced by c. Unlike a collection, a playlist can have the same item several times.
    // The replaced movie is deleted, or stays as a version of the other one.
    [Theory]
    [InlineData(typeof(Playlist), "aba", "cbc", true)]
    [InlineData(typeof(Playlist), "aab", "ccb", true)]
    [InlineData(typeof(Playlist), "abc", "cbc", true)]
    [InlineData(typeof(Playlist), "abc", "cbc", false)]
    [InlineData(typeof(BoxSet), "abc", "bc", true)]
    [InlineData(typeof(BoxSet), "abc", "bc", false)]
    [InlineData(typeof(BoxSet), "ab", "cb", false)]
    public async Task Replacement_TakesOverLinks(Type parentType, string before, string after, bool isDeleted)
    {
        var movies = "abc".ToDictionary(c => c, c => CreateMovie(c.ToString()));
        await ApplyAsync(movies.Values.Select(m => Save(m)).ToArray());
        var parent = (Folder)Activator.CreateInstance(parentType)!;
        parent.Id = Guid.NewGuid();
        parent.Name = "List";
        parent.LinkedChildren = before.Select(c => new LinkedChild { ItemId = movies[c].Id, Type = LinkedChildType.Manual }).ToArray();
        await ApplyAsync(Save(parent));

        await ApplyAsync(isDeleted ? Delete(movies['a'], movies['c'].Id) : Save(movies['a']) with { ReplacementId = movies['c'].Id });

        Assert.Equal(after, string.Concat(GetLinks(parent.Id).Select(id => movies.Single(m => m.Value.Id.Equals(id)).Key)));
    }

    [Fact]
    public async Task UserDataOfDeletedItem_GoesToItemWithSameKey()
    {
        var old = CreateMovie("a");
        await ApplyAsync(Save(old));
        AddUserData(old.Id, "tmdb", 5);
        await ApplyAsync(Delete(old));
        using (var context = CreateDbContext())
        {
            Assert.NotNull(context.UserData.Single().RetentionDate);
        }

        var unrelated = CreateMovie("b");
        var same = CreateMovie("c");
        await ApplyAsync(Save(unrelated, keys: "other"), Save(same, keys: ["tmdb", "path"]));

        using var result = CreateDbContext();
        var rows = result.UserData.ToList();
        Assert.Equal(["path", "tmdb"], rows.Select(r => r.CustomDataKey).Order());
        Assert.All(rows, r => Assert.Equal((same.Id, 5, null), (r.ItemId, r.PlayCount, r.RetentionDate)));
        Assert.Empty(unrelated.UserData!);
    }

    // The rows are written again under the keys of the new item. Goes through all columns, so that it fails for one that is added later.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UserDataOfDeletedItem_IsMovedWithAllColumns(bool hasReplacement)
    {
        var columns = typeof(UserData).GetProperties()
            .Where(c => c.Name is not (nameof(UserData.ItemId) or nameof(UserData.Item) or nameof(UserData.UserId) or nameof(UserData.User) or nameof(UserData.CustomDataKey) or nameof(UserData.RetentionDate)))
            .ToList();
        var old = CreateMovie("a");
        await ApplyAsync(Save(old));
        var data = new UserData { ItemId = old.Id, Item = null, UserId = _userId, User = null, CustomDataKey = "tmdb" };
        foreach (var (index, column) in columns.Index())
        {
            var type = Nullable.GetUnderlyingType(column.PropertyType) ?? column.PropertyType;
            object value = type == typeof(bool) ? true : type == typeof(DateTime) ? new DateTime(2020, 1, index + 1, 0, 0, 0, DateTimeKind.Utc) : Convert.ChangeType(index + 1, type, CultureInfo.InvariantCulture);
            column.SetValue(data, value);
        }

        using (var context = CreateDbContext())
        {
            context.UserData.Add(data);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var other = CreateMovie("b");
        await (hasReplacement
            ? ApplyAsync(Save(other, keys: "path"), Delete(old, other.Id))
            : ApplyAsync(Save(other, keys: ["tmdb", "path"]), Delete(old)));
        if (!hasReplacement)
        {
            await ApplyAsync(Save(other, keys: ["tmdb", "path"]));
        }

        using var result = CreateDbContext();
        var rows = result.UserData.Where(e => e.ItemId.Equals(other.Id)).ToList();
        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.All(columns, c => Assert.Equal((c.Name, c.GetValue(data)), (c.Name, c.GetValue(r)))));
    }

    // An item that was there all the time keeps what the user did with it, unless it takes the place of the deleted one.
    [Theory]
    [InlineData(false, false, 2)]
    [InlineData(true, false, 5)]
    [InlineData(false, true, 5)]
    public async Task UserDataOfDeletedItem_DoesNotReplaceThatOfOthers(bool isHeir, bool isFirstRefresh, int expected)
    {
        var old = CreateMovie("a");
        var other = CreateMovie("b");
        await ApplyAsync(Save(old), Save(other));
        AddUserData(old.Id, "tmdb", 5);
        AddUserData(other.Id, "tmdb", 2);

        var update = Save(other, CreateSource(other, "Actor") with { IsFirstRefresh = isFirstRefresh }, "tmdb") with { Kind = PersistenceOperationKind.Update };
        var plan = CreatePlan([update, Delete(old)]) with { UserDataHeirs = isHeir ? [(other.Id, ["tmdb"])] : [] };
        await _repository.ApplyPersistencePlanAsync(plan, CancellationToken.None);

        using var context = CreateDbContext();
        Assert.Equal(expected, context.UserData.Single(u => u.ItemId.Equals(other.Id)).PlayCount);
        Assert.Equal(expected, Assert.Single(other.UserData!).PlayCount);
    }

    [Fact]
    public async Task InvalidPlan_IsRejected()
    {
        var movie = CreateMovie("a");
        await Assert.ThrowsAsync<ArgumentException>(() => ApplyAsync(Save(movie) with { ItemId = Guid.NewGuid() }));
        await Assert.ThrowsAsync<ArgumentException>(() => ApplyAsync(Delete(movie) with { ItemId = Guid.Empty }));
        await Assert.ThrowsAsync<ArgumentException>(() => ApplyAsync(Delete(movie) with { ItemId = BaseItemRepository.PlaceholderId }));
    }

    [Fact]
    public async Task NumberOfQueries_DoesNotDependOnNumberOfItems()
    {
        var small = await CountAsync(10);
        var large = await CountAsync(10_000);

        Assert.True(small == large, $"{small} queries for 10 items, {large} for 10000");

        async Task<int> CountAsync(int count)
        {
            var movies = Enumerable.Range(0, count).Select(i =>
            {
                var movie = CreateMovie(count + "-" + i);
                movie.Genres = ["Genre " + (i % 50).ToString(CultureInfo.InvariantCulture)];
                return movie;
            }).ToList();
            var operations = movies.Select(m => Save(m, CreateSource(m, "Actor " + m.Name), m.Name)).ToArray();

            _counter.Reset();
            await ApplyAsync(operations);
            await ApplyAsync(operations);
            await ApplyAsync(movies.Select(m => Delete(m)).ToArray());
            var result = _counter.Count;

            using var context = CreateDbContext();
            Assert.Empty(context.BaseItems.Where(e => e.Path!.EndsWith(".mkv")));
            return result;
        }
    }

    [Fact]
    public async Task NumberOfQueries_DoesNotDependOnNumberOfMovedFolders()
    {
        var small = await CountAsync(2);
        var large = await CountAsync(500);

        Assert.True(small == large, $"{small} queries for 2 folders, {large} for 500");

        async Task<int> CountAsync(int count)
        {
            var parents = Enumerable.Range(0, 2).Select(i => CreateFolder<Folder>($"{count}-{i}", _root)).ToList();
            var folders = Enumerable.Range(0, count).Select(i => CreateFolder<Folder>($"{count}-0/{i}", parents[0])).ToList();
            var movies = folders.ConvertAll(f => new Movie { Id = Guid.NewGuid(), Name = f.Name, Path = f.Path + "/Movie.mkv", ParentId = f.Id });
            await ApplyAsync([.. parents.Select(p => Save(p)), .. folders.Select(f => Save(f)), .. movies.Select(m => Save(m))]);
            folders.ForEach(f => f.ParentId = parents[1].Id);
            var operations = folders.Select(f => Save(f) with { Kind = PersistenceOperationKind.Update }).ToArray();

            _counter.Reset();
            await ApplyAsync(operations);
            var result = _counter.Count;

            using var context = CreateDbContext();
            Assert.Equal(2 * count, context.AncestorIds.Count(a => a.ParentItemId.Equals(parents[1].Id)));
            Assert.Equal(0, context.AncestorIds.Count(a => a.ParentItemId.Equals(parents[0].Id)));
            return result;
        }
    }

    // A folder has become a photo album, which is another item. The plan has the folder that is put into it, but not what was in there already.
    [Fact]
    public async Task FolderPutSomewhereElse_TakesItsContentsWithIt()
    {
        var otherLibrary = new CollectionFolder { Id = Guid.NewGuid(), Name = "Other library", Path = "/config/other" };
        var old = CreateFolder<Folder>("Trip", _root);
        var day = CreateFolder<Folder>("Trip/Day 1", old);
        var inner = CreateFolder<Folder>("Trip/Day 1/Morning", day);
        var moved = CreateFolder<Folder>("Trip/Day 1/Moved", day);
        var season = CreateFolder<Season>("Show", _root);
        var movie = CreateFile<Movie>("a.mkv", inner);
        var trailer = CreateFile<Trailer>("a-trailer.mkv", null);
        (trailer.OwnerId, trailer.ExtraType) = (movie.Id, ExtraType.Trailer);
        var episode = CreateFile<Episode>("S01E01.mkv", day);
        episode.SeasonId = season.Id;
        var shared = CreateFile<Movie>("shared.mkv", day);
        var video = CreateFile<Video>("video.mkv", moved);
        await ApplyAsync(Save(otherLibrary), Save(old), Save(day), Save(inner), Save(moved), Save(season), Save(movie), Save(trailer), Save(episode), Save(video));
        await _repository.ApplyPersistencePlanAsync(CreatePlan([]) with { Operations = [Save(shared) with { LibraryIds = [_library.Id, otherLibrary.Id] }] }, CancellationToken.None);

        // One of the folders goes into another one that the plan does not have, and which is not where it was either.
        var album = CreateFolder<PhotoAlbum>("Trip", _root);
        day.ParentId = album.Id;
        moved.ParentId = inner.Id;
        await ApplyAsync(Save(album), Save(day) with { Kind = PersistenceOperationKind.Update }, Save(moved) with { Kind = PersistenceOperationKind.Update }, Delete(old));

        using var context = CreateDbContext();
        Assert.False(context.BaseItems.Any(e => e.Id.Equals(old.Id)));
        AssertIsIn(day, album, _root, _library);
        AssertIsIn(inner, day, album, _root, _library);
        AssertIsIn(movie, inner, day, album, _root, _library);
        AssertIsIn(trailer, _library);
        AssertIsIn(episode, day, season, album, _root, _library);
        AssertIsIn(shared, day, album, _root, _library, otherLibrary);
        AssertIsIn(moved, inner, day, album, _root, _library);
        AssertIsIn(video, moved, inner, day, album, _root, _library);

        static T CreateFile<T>(string name, Folder? folder)
            where T : BaseItem, new()
            => new() { Id = Guid.NewGuid(), Name = name, Path = "/media/movies/files/" + name, ParentId = folder?.Id ?? Guid.Empty };

        void AssertIsIn(BaseItem item, params BaseItem[] ancestors)
        {
            Assert.True(context.BaseItems.Any(e => e.Id.Equals(item.Id)), item.Name + " is gone");
            var names = context.AncestorIds.Where(a => a.ItemId.Equals(item.Id)).Select(a => a.ParentItem.Type + a.ParentItem.Name).AsEnumerable();
            Assert.Equal(ancestors.Select(a => a.GetType().FullName + a.Name).Order(StringComparer.Ordinal), names.Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public async Task KnownFiles_AreThoseOfTheLibrary()
    {
        var movie = CreateMovie("a");
        movie.Size = 5;
        movie.DateModified = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var folder = new Folder { Id = Guid.NewGuid(), Name = "Folder", Path = "/media/movies/Folder", ParentId = _root.Id };
        var missing = new Episode { Id = Guid.NewGuid(), Name = "Missing", IsVirtualItem = true, Path = "/media/movies/missing.mkv", ParentId = _root.Id };
        var subtitles = new MediaStream { Index = 1, Type = MediaStreamType.Subtitle, IsExternal = true, Path = "/config/a.srt" };
        var audio = new MediaStream { Index = 2, Type = MediaStreamType.Audio, IsExternal = true, Path = "/media/movies/a.mka" };
        await ApplyAsync(Save(movie, CreateSource(movie, "Actor") with { MediaStreams = [subtitles, audio] }), Save(folder), Save(missing));
        var elsewhere = CreateMovie("b");
        await _repository.ApplyPersistencePlanAsync(new PersistencePlan { LibraryId = Guid.NewGuid(), Operations = [Save(elsewhere)] }, CancellationToken.None);

        var files = new List<KnownFile>();
        await foreach (var file in _repository.GetKnownFilesAsync(_library.Id, null, CancellationToken.None))
        {
            files.Add(file);
        }

        var known = Assert.Single(files);
        Assert.Equal((movie.Id, movie.Path, 5, movie.DateModified), (known.ItemId, known.Path, known.Size, known.DateModifiedUtc));
        Assert.Equal(["/config/a.srt", "/media/movies/a.mka"], known.ExternalFilePaths.Order(StringComparer.Ordinal));
    }

    // The probe does not mark lyrics as external. Those in the song itself have no path.
    [Fact]
    public async Task KnownFiles_HaveTheirLyrics()
    {
        var song = new Audio { Id = Guid.NewGuid(), Name = "Song", Path = "/media/movies/song.mp3", ParentId = _root.Id };
        MediaStream[] streams =
        [
            new() { Index = 0, Type = MediaStreamType.Audio },
            new() { Index = 1, Type = MediaStreamType.Lyric },
            new() { Index = 2, Type = MediaStreamType.Lyric, Path = "/media/movies/song.lrc" }
        ];
        await ApplyAsync(Save(song, CreateSource(song, "Actor") with { MediaStreams = streams }));

        var files = new List<KnownFile>();
        await foreach (var file in _repository.GetKnownFilesAsync(_library.Id, null, CancellationToken.None))
        {
            files.Add(file);
        }

        Assert.Equal(["/media/movies/song.lrc"], Assert.Single(files).ExternalFilePaths);
    }

    [Fact]
    public async Task KnownFiles_HaveWhatTellsWhetherTheyAreOutdated()
    {
        var movie = CreateMovie("a");
        movie.DateLastSaved = new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        movie.DateLastRefreshed = new DateTime(2021, 1, 2, 0, 0, 0, DateTimeKind.Utc);
        movie.ImageInfos =
        [
            new ItemImageInfo { Path = "/media/movies/a.jpg", Type = ImageType.Primary },
            new ItemImageInfo { Path = "https://example.com/a.jpg", Type = ImageType.Backdrop }
        ];
        var part = CreateMovie("a-part2");
        part.OwnerId = movie.Id;
        var extra = CreateMovie("a-trailer");
        extra.OwnerId = movie.Id;
        extra.ExtraType = ExtraType.Trailer;
        await ApplyAsync(Save(movie), Save(part), Save(extra));

        var files = new Dictionary<Guid, KnownFile>();
        await foreach (var file in _repository.GetKnownFilesAsync(_library.Id, null, CancellationToken.None))
        {
            files.Add(file.ItemId, file);
        }

        Assert.Equal((movie.DateLastSaved, movie.DateLastRefreshed), (files[movie.Id].DateLastSavedUtc, files[movie.Id].DateLastRefreshedUtc));
        Assert.Equal(["/media/movies/a.jpg"], files[movie.Id].ImagePaths);
        Assert.Equal((false, true, false), (files[movie.Id].IsPartOfOtherItem, files[part.Id].IsPartOfOtherItem, files[extra.Id].IsPartOfOtherItem));
    }

    // The data folder of the server is stored as a placeholder. What is in there still belongs to the folders around it.
    [Theory]
    [InlineData("/media/movies/A", true, "/media/movies/A/a.mkv", "/media/movies/A/Sub/b.mkv")]
    [InlineData("/media/movies/A/", false, "/media/movies/A/a.mkv")]
    [InlineData("/media/movies/A/a.mkv", true, "/media/movies/A/a.mkv")]
    [InlineData("/media/movies", false, "/media/movies/c.mkv")]
    [InlineData("/media/movies/Gone", true)]
    [InlineData("/config/library", true, "/config/library/d.mkv")]
    [InlineData("/config", true, "/config/library/d.mkv")]
    [InlineData("/Config/", true, "/config/library/d.mkv")]
    [InlineData("/conf", true)]
    [InlineData("/", true, "/config/library/d.mkv", "/media/movies/A/a.mkv", "/media/movies/A/Sub/b.mkv", "/media/movies/A 2/a.mkv", "/media/movies/c.mkv")]
    public async Task KnownFiles_CanBeLimitedToAFolder(string path, bool includesSubfolders, params string[] expected)
    {
        string[] paths = ["/media/movies/A/a.mkv", "/media/movies/A/Sub/b.mkv", "/media/movies/A 2/a.mkv", "/media/movies/c.mkv", "/config/library/d.mkv"];
        var movies = paths.Select(GetPath).Select(p => new Movie { Id = Guid.NewGuid(), Name = p, Path = p, ParentId = _root.Id }).ToList();
        await ApplyAsync(movies.Select(m => Save(m, CreateSource(m, "Actor") with
        {
            MediaStreams = [new MediaStream { Index = 0, Type = MediaStreamType.Subtitle, IsExternal = true, Path = m.Path + ".srt" }]
        })).ToArray());

        var files = new List<KnownFile>();
        await foreach (var file in _repository.GetKnownFilesAsync(_library.Id, new FolderScope(GetPath(path), includesSubfolders), CancellationToken.None))
        {
            files.Add(file);
        }

        Assert.Equal(expected.Select(GetPath).Order(StringComparer.Ordinal), files.Select(f => f.Path).Order(StringComparer.Ordinal));
        Assert.All(files, f => Assert.Equal([f.Path + ".srt"], f.ExternalFilePaths));
    }

    // On Windows, the case of a path makes no difference. The database only knows that for ASCII letters.
    [Theory]
    [InlineData("/media/movies/A", true, false, "/media/movies/A/a.mkv", "/media/movies/A/É.mkv")]
    [InlineData("/media/movies/a", true, false, "/media/movies/a/x.mkv")]
    [InlineData("/Media/MOVIES", true, false)]
    [InlineData("/Media/MOVIES/a", true, true, "/media/movies/A/a.mkv", "/media/movies/A/É.mkv", "/media/movies/a/x.mkv")]
    [InlineData("/Media/MOVIES", false, true, "/media/movies/c.mkv")]
    [InlineData("/media/movies/É", true, true, "/media/movies/A/a.mkv", "/media/movies/A/É.mkv", "/media/movies/A 2/a.mkv", "/media/movies/a/x.mkv", "/media/movies/c.mkv")]
    public async Task LimitToFolder_OnlyLooksAtTheCaseIfItMatters(string path, bool includesSubfolders, bool ignoresCase, params string[] expected)
    {
        string[] paths = ["/media/movies/A/a.mkv", "/media/movies/A/É.mkv", "/media/movies/A 2/a.mkv", "/media/movies/a/x.mkv", "/media/movies/c.mkv"];
        await ApplyAsync(paths.Select(GetPath).Select(p => Save(new Movie { Id = Guid.NewGuid(), Name = p, Path = p, ParentId = _root.Id })).ToArray());

        using var context = CreateDbContext();
        var found = BaseItemRepository.LimitToFolder(context.BaseItems.Where(e => e.Path!.EndsWith(".mkv")), GetPath(path), includesSubfolders, ignoresCase, hasDataFolders: false).Select(e => e.Path!).ToList();

        Assert.Equal(expected.Select(GetPath).Order(StringComparer.Ordinal), found.Order(StringComparer.Ordinal));
    }

    // Their folders are in the data folder of the server, and there can be many more of them than files.
    [Fact]
    public async Task KnownItemsOfAFolder_DoNotReadThePeopleOfTheServer()
    {
        await ApplyAsync(Enumerable.Range(1, 20).Select(i => Save(CreateMovie("a" + i))).ToArray());
        var scope = new FolderScope(_root.Path);
        await AddPeopleAsync(10);
        var few = await CountAsync();
        await AddPeopleAsync(1000);
        var many = await CountAsync();

        Assert.All(few.Zip(many), s => Assert.InRange(s.Second, 1, s.First * 1.2));

        async Task<int[]> CountAsync() =>
        [
            await CountStepsAsync(async () => Assert.Equal(20, await _repository.GetKnownFilesAsync(_library.Id, scope, CancellationToken.None).CountAsync())),
            await CountStepsAsync(async () => Assert.Empty(await _repository.GetKnownFoldersAsync(_library.Id, new FolderScope(GetPath("/media/movies/a1")), CancellationToken.None))),
            await CountStepsAsync(() =>
            {
                Assert.Equal(20, _repository.GetKnownFileItems(_library.Id, scope).Count);
                return Task.CompletedTask;
            })
        ];

        async Task AddPeopleAsync(int count)
        {
            await using var context = CreateDbContext();
            context.BaseItems.AddRange(Enumerable.Range(1, count).Select(i => new BaseItemEntity { Id = Guid.NewGuid(), Type = typeof(Person).FullName!, Path = $"%Data%/metadata/People/{count}-{i}" }));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task KnownItemsOfAFolder_DoNotReadTheRestOfTheLibrary()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The index on the path does not help if the case makes no difference");

        var scope = new FolderScope(GetPath("/media/movies/A"));
        await AddAsync("A", 10);
        var alone = await CountAsync();
        await AddAsync("B", 500);
        var withOthers = await CountAsync();

        Assert.All(alone.Zip(withOthers), s => Assert.InRange(s.Second, 1, s.First * 1.2));

        async Task<int[]> CountAsync() =>
        [
            await CountStepsAsync(async () => Assert.Equal(10, await _repository.GetKnownFilesAsync(_library.Id, scope, CancellationToken.None).CountAsync())),
            await CountStepsAsync(async () => Assert.Empty(await _repository.GetKnownFoldersAsync(_library.Id, scope, CancellationToken.None))),
            await CountStepsAsync(() =>
            {
                Assert.Equal(10, _repository.GetKnownFileItems(_library.Id, scope).Count);
                return Task.CompletedTask;
            })
        ];

        Task AddAsync(string folder, int count) => ApplyAsync(Enumerable.Range(1, count).Select(i => Save(CreateMovie($"{folder}/{i}"))).ToArray());
    }

    [Fact]
    public async Task KnownItemsOfALibrary_DoNotReadTheOtherLibraries()
    {
        await AddAsync(_library.Id, 10);
        var alone = await CountAsync();
        var other = Guid.NewGuid();
        await using (var context = CreateDbContext())
        {
            context.BaseItems.Add(new BaseItemEntity { Id = other, Type = typeof(CollectionFolder).FullName!, IsFolder = true });
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await AddAsync(other, 500);
        var withOther = await CountAsync();

        Assert.All(alone.Zip(withOther), s => Assert.InRange(s.Second, 1, s.First * 1.2));

        async Task<int[]> CountAsync() =>
        [
            await CountStepsAsync(async () => Assert.Equal(10, (await _repository.GetKnownFoldersAsync(_library.Id, null, CancellationToken.None)).Count)),
            await CountStepsAsync(async () => Assert.Equal(10, await _repository.GetKnownFilesAsync(_library.Id, null, CancellationToken.None).CountAsync())),
            await CountStepsAsync(() =>
            {
                Assert.Equal(10, _repository.GetKnownFileItems(_library.Id, null).Count);
                return Task.CompletedTask;
            }),
            await CountStepsAsync(() =>
            {
                Assert.Empty(_repository.GetEmptyFolders(_library.Id));
                return Task.CompletedTask;
            })
        ];

        async Task AddAsync(Guid libraryId, int count)
        {
            await using var context = CreateDbContext();
            for (var i = 0; i < count; i++)
            {
                var series = new BaseItemEntity { Id = Guid.NewGuid(), Type = typeof(Series).FullName!, IsFolder = true, Path = $"/media/{libraryId}/{i}" };
                var episode = new BaseItemEntity { Id = Guid.NewGuid(), Type = typeof(Episode).FullName!, ParentId = series.Id, Path = $"/media/{libraryId}/{i}/1.mkv" };
                context.BaseItems.AddRange(series, episode);
                context.BaseItemImageInfos.Add(new BaseItemImageInfo { Id = Guid.NewGuid(), ItemId = series.Id, Item = null!, Path = series.Path + "/poster.jpg" });
                context.AncestorIds.AddRange(new[] { series, episode }.Select(e => new AncestorId { ItemId = e.Id, ParentItemId = libraryId, Item = null!, ParentItem = null! }));
            }

            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task KnownFolders_CanBeLimitedToAFolder()
    {
        var series = new[] { "A", "A 2" }.Select(n => new Series { Id = Guid.NewGuid(), Name = n, Path = GetPath("/media/movies/" + n), ParentId = _root.Id, ImageInfos = [new ItemImageInfo { Path = $"/media/movies/{n}/poster.jpg" }] }).ToList();
        var season = new Season { Id = Guid.NewGuid(), Name = "Season 1", Path = GetPath("/media/movies/A/Season 1"), ParentId = series[0].Id, SeriesId = series[0].Id };
        var withoutFolder = new Season { Id = Guid.NewGuid(), Name = "Season 2", ParentId = series[0].Id, SeriesId = series[0].Id };
        await ApplyAsync([.. series.Select(s => Save(s)), Save(season), Save(withoutFolder)]);

        var folders = await _repository.GetKnownFoldersAsync(_library.Id, new FolderScope(GetPath("/media/movies/A")), CancellationToken.None);

        Assert.Equal([series[0].Path, season.Path], folders.Select(f => f.Path).Order(StringComparer.Ordinal));
        Assert.Equal(["/media/movies/A/poster.jpg"], folders.Single(f => f.ItemId.Equals(series[0].Id)).ImagePaths);
    }

    [Fact]
    public async Task KnownFolders_AreTheContainersOfTheLibrary()
    {
        var series = new Series { Id = Guid.NewGuid(), Name = "Series", ParentId = _root.Id };
        series.Path = "/media/shows/Series";
        series.DateLastSaved = new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        series.DateLastRefreshed = new DateTime(2021, 1, 2, 0, 0, 0, DateTimeKind.Utc);
        series.ImageInfos = [new ItemImageInfo { Path = "/media/shows/Series/poster.jpg", Type = ImageType.Primary }];
        var season = new Season { Id = Guid.NewGuid(), Name = "Season 1", ParentId = series.Id, SeriesId = series.Id };
        var missing = new Season { Id = Guid.NewGuid(), Name = "Season 2", ParentId = series.Id, SeriesId = series.Id, IsVirtualItem = true };
        await ApplyAsync(Save(series), Save(season), Save(missing), Save(CreateMovie("a")));
        var elsewhere = new Series { Id = Guid.NewGuid(), Name = "Elsewhere", ParentId = _root.Id };
        await _repository.ApplyPersistencePlanAsync(new PersistencePlan { LibraryId = Guid.NewGuid(), Operations = [Save(elsewhere)] }, CancellationToken.None);

        var folders = (await _repository.GetKnownFoldersAsync(_library.Id, null, CancellationToken.None)).ToDictionary(f => f.ItemId);

        Assert.Contains(series.Id, folders.Keys);
        Assert.Contains(season.Id, folders.Keys);
        Assert.DoesNotContain(missing.Id, folders.Keys);
        Assert.DoesNotContain(elsewhere.Id, folders.Keys);
        Assert.Equal((series.Path, series.DateLastSaved, series.DateLastRefreshed), (folders[series.Id].Path, folders[series.Id].DateLastSavedUtc, folders[series.Id].DateLastRefreshedUtc));
        Assert.Equal(["/media/shows/Series/poster.jpg"], folders[series.Id].ImagePaths);
        Assert.Null(folders[season.Id].Path);
    }

    [Fact]
    public async Task KnownItems_AreTheLibraryAndAllFolders()
    {
        var series = new Series { Id = Guid.NewGuid(), Name = "The Séries", Path = "/config/metadata/Series", ParentId = _root.Id };
        series.SetProviderId(MetadataProvider.Tvdb, "123");
        var season = new Season { Id = Guid.NewGuid(), Name = "Season 1", ParentId = series.Id, SeriesId = series.Id, IndexNumber = 1 };
        var episode = new Episode { Id = Guid.NewGuid(), Name = "Pilot", Path = "/config/metadata/Series/1.mkv", ParentId = series.Id, SeriesId = series.Id, SeasonId = season.Id };
        var version = new Episode { Id = Guid.NewGuid(), Name = "Pilot", Path = "/config/metadata/Series/1 - 4k.mkv", ParentId = series.Id, OwnerId = episode.Id };
        version.SetPrimaryVersionId(episode.Id);
        await ApplyAsync(Save(series), Save(season), Save(episode), Save(version));
        var otherSeries = new Series { Id = Guid.NewGuid(), Name = "Other", ParentId = _root.Id };
        var otherMovie = CreateMovie("other");
        await _repository.ApplyPersistencePlanAsync(new PersistencePlan { LibraryId = Guid.NewGuid(), Operations = [Save(otherSeries), Save(otherMovie)] }, CancellationToken.None);

        var folders = _repository.GetKnownFolderItems(_library.Id);
        var files = _repository.GetKnownFileItems(_library.Id, null);
        Assert.All(folders, f => Assert.True(f.IsFolder));
        Assert.All(files, f => Assert.False(f.IsFolder));
        var items = folders.Concat(files).ToDictionary(i => i.ItemId);

        Assert.Equal((typeof(Series).FullName, "/config/metadata/Series", _root.Id), (items[series.Id].Type, items[series.Id].Path, items[series.Id].ParentId));
        Assert.Equal([KeyValuePair.Create("Tvdb", "123")], items[series.Id].ProviderIds);
        Assert.False(string.IsNullOrEmpty(items[series.Id].CleanName));
        Assert.Equal((null, 1, true), (items[season.Id].Path, items[season.Id].IndexNumber, items[season.Id].IsFolder));
        Assert.Equal(("/config/metadata/Series/1.mkv", season.Id, false), (items[episode.Id].Path, items[episode.Id].SeasonId, items[episode.Id].IsFolder));
        Assert.Equal((Guid.Empty, false), (items[episode.Id].OwnerId, items[episode.Id].IsVersion));
        Assert.Equal((episode.Id, true), (items[version.Id].OwnerId, items[version.Id].IsVersion));
        Assert.Equal((true, true, false), (items[series.Id].IsInLibrary, items[episode.Id].IsInLibrary, items[otherSeries.Id].IsInLibrary));
        Assert.DoesNotContain(otherMovie.Id, items.Keys);
    }

    [Fact]
    public async Task KnownFileItems_CanBeLimitedToAFolderOrAnOwner()
    {
        var (movie, other) = (CreateMovie("A/a"), CreateMovie("A 2/a"));
        var trailer = new Trailer { Id = Guid.NewGuid(), Name = "Trailer", Path = GetPath("/media/movies/A/trailers/t.mkv"), OwnerId = movie.Id, ExtraType = ExtraType.Trailer };
        await ApplyAsync(Save(movie), Save(other), Save(trailer));

        Assert.Equal(new[] { movie.Id, trailer.Id }.Order(), _repository.GetKnownFileItems(_library.Id, new FolderScope(GetPath("/media/movies/A"))).Select(i => i.ItemId).Order());
        Assert.Equal([movie.Id], _repository.GetKnownFileItems(_library.Id, new FolderScope(GetPath("/media/movies/A"), false)).Select(i => i.ItemId));
        Assert.Equal([trailer.Id], _repository.GetKnownOwnedItems([movie.Id, other.Id]).Select(i => i.ItemId));
        Assert.Empty(_repository.GetKnownOwnedItems([]));
    }

    [Fact]
    public async Task KnownChildren_AreInTheFolderOrTheSeason()
    {
        var series = new Series { Id = Guid.NewGuid(), Name = "Series", ParentId = _root.Id };
        var season = new Season { Id = Guid.NewGuid(), Name = "Season 1", ParentId = series.Id, SeriesId = series.Id };
        var loose = new Episode { Id = Guid.NewGuid(), Name = "1", Path = "/media/shows/Series/1.mkv", ParentId = series.Id, SeasonId = season.Id };
        var inside = new Episode { Id = Guid.NewGuid(), Name = "2", Path = "/media/shows/Series/Season 1/2.mkv", ParentId = season.Id, SeasonId = season.Id };
        await ApplyAsync(Save(series), Save(season), Save(loose), Save(inside), Save(CreateMovie("a")));

        Assert.Equal(new[] { loose.Id, inside.Id }.Order(), _repository.GetKnownChildren([season.Id]).Select(i => i.ItemId).Order());
        Assert.Equal(new[] { season.Id, loose.Id }.Order(), _repository.GetKnownChildren([series.Id]).Select(i => i.ItemId).Order());
        Assert.Equal(3, _repository.GetKnownChildren([series.Id, season.Id]).Count);
        Assert.Empty(_repository.GetKnownChildren([]));
    }

    [Fact]
    public async Task KnownItems_NeedTheSameQueriesForAnyNumberOfItems()
    {
        await ApplyAsync(Save(CreateMovie("first")));
        var few = Count();
        await ApplyAsync(Enumerable.Range(0, 50).Select(i => Save(CreateMovie($"movie {i}"))).ToArray());

        Assert.Equal(few, Count());

        int Count()
        {
            _counter.Reset();
            _repository.GetKnownFolderItems(_library.Id);
            _repository.GetKnownFileItems(_library.Id, null);
            _repository.GetKnownChildren([_root.Id, _library.Id]);
            return _counter.Count;
        }
    }

    [Fact]
    public async Task ItemsByPath_AreCompleteItems()
    {
        var movie = CreateMovie("a");
        movie.Genres = ["Drama"];
        movie.SetProviderId(MetadataProvider.Tmdb, "1");
        var internalItem = new Genre { Id = Guid.NewGuid(), Name = "Drama", Path = "/config/Drama" };
        await ApplyAsync(Save(movie), Save(internalItem), Save(CreateMovie("b")));

        var items = _repository.GetItemsByPath([movie.Path, movie.Path, internalItem.Path, "/unknown"]);

        Assert.Equal(new[] { movie.Id, internalItem.Id }.Order(), items.Select(i => i.Id).Order());
        var stored = Assert.Single(items.OfType<Movie>());
        Assert.Equal(("1", movie.Path), (stored.GetProviderId(MetadataProvider.Tmdb), stored.Path));
        Assert.Equal(["Drama"], stored.Genres);
        Assert.Empty(_repository.GetItemsByPath([]));
    }

    [Fact]
    public async Task EmptyFolders_HaveNothingWithAFile()
    {
        var full = CreateSeries("Full");
        var empty = CreateSeries("Empty");
        var missingOnly = CreateSeries("Missing only");
        var loose = CreateSeries("Loose");
        var looseSeason = new Season { Id = Guid.NewGuid(), Name = "Season 1", ParentId = loose.Id, SeriesId = loose.Id };
        await ApplyAsync(
            Save(full),
            Save(empty),
            Save(missingOnly),
            Save(loose),
            Save(looseSeason),
            Save(CreateEpisode(full.Id)),
            Save(CreateEpisode(missingOnly.Id, isVirtual: true)),
            Save(CreateEpisode(loose.Id, looseSeason.Id)));
        await ApplyAsync(Save(CreateBoxSet("Collection")));

        Assert.Equal(["Empty", "Missing only"], _repository.GetEmptyFolders(_library.Id).Select(f => f.Name).Order());
        Assert.Empty(_repository.GetEmptyFolders(Guid.NewGuid()));

        Series CreateSeries(string name) => new() { Id = Guid.NewGuid(), Name = name, Path = "/media/movies/" + name, ParentId = _root.Id };

        static Episode CreateEpisode(Guid parentId, Guid seasonId = default, bool isVirtual = false)
            => new() { Id = Guid.NewGuid(), Name = "Episode", ParentId = parentId, SeasonId = seasonId, IsVirtualItem = isVirtual, Path = isVirtual ? null : "/media/" + parentId };
    }

    [Fact]
    public async Task UsedNames_AreThoseThatItemsStillHave()
    {
        var movie = CreateMovie("a");
        (movie.Genres, movie.Studios) = (["Sci-Fi", "Drama"], ["Studio"]);
        var song = new Audio { Id = Guid.NewGuid(), Name = "Song", Path = "/media/movies/song.mp3", ParentId = _root.Id, Genres = ["Rock"], Artists = ["Björk"], AlbumArtists = ["AC/DC"] };
        await ApplyAsync(Save(movie, CreateSource(movie, "Émile") with { People = [new PersonInfo { Name = "Émile", Type = PersonKind.Actor }, new PersonInfo { Name = "Actor ", Type = PersonKind.Actor }] }), Save(song));

        Assert.Equal(["Drama", "Sci-Fi"], GetUsed(BaseItemKind.Genre, "sci fi", "Drama", "Rock", "Comedy"));
        Assert.Equal(["Rock"], GetUsed(BaseItemKind.MusicGenre, "rock", "Drama"));
        Assert.Equal(["Studio"], GetUsed(BaseItemKind.Studio, "Studio", "Björk"));
        Assert.Equal(["AC/DC", "Björk"], GetUsed(BaseItemKind.MusicArtist, "Bjork", "ac dc", "Émile"));
        Assert.Equal(["Actor", "Émile"], GetUsed(BaseItemKind.Person, "Émile ", "actor", "Writer"));
        Assert.Empty(GetUsed(BaseItemKind.Person));

        // Nobody is credited any more, whether or not the name is still there.
        await ApplyAsync(Delete(movie));
        Assert.Empty(GetUsed(BaseItemKind.Person, "Émile", "Actor"));
        Assert.Empty(GetUsed(BaseItemKind.Genre, "Drama"));

        string[] GetUsed(BaseItemKind kind, params string[] names) => _repository.GetUsedNames(kind, names).Order(StringComparer.Ordinal).ToArray();
    }

    // The scan of a few folders asks about everybody who was credited in the changed files.
    [Theory]
    [InlineData(BaseItemKind.Genre)]
    [InlineData(BaseItemKind.Person)]
    public async Task UsedNames_CanBeAnyNumber(BaseItemKind kind)
    {
        var movie = CreateMovie("a");
        movie.Genres = ["Name 7"];
        await ApplyAsync(Save(movie, CreateSource(movie, "Name 7") with { People = [new PersonInfo { Name = "Name 7", Type = PersonKind.Actor }] }));

        Assert.Equal(["Name 7"], _repository.GetUsedNames(kind, Enumerable.Range(0, 60000).Select(i => "Name " + i).ToList()));
    }

    [Fact]
    public async Task MoviesOfCollection_AreFoundByTheExactName()
    {
        const string Name = "Ocean's \"Trilogy\" & Müller";
        var (first, second, other, version) = (CreateMovie("a"), CreateMovie("b"), CreateMovie("c"), CreateMovie("d"));
        (first.CollectionName, second.CollectionName, other.CollectionName, version.CollectionName) = (Name, Name, Name + " 2", Name);
        version.PrimaryVersionId = first.Id;
        await ApplyAsync(Save(first), Save(second), Save(other), Save(version));

        Assert.Equal(new[] { first.Id, second.Id }.Order(), _repository.GetMoviesOfCollection(Name, [_root.Id]).Order());
        Assert.Equal([other.Id], _repository.GetMoviesOfCollection(Name + " 2", [_root.Id]));
        Assert.Empty(_repository.GetMoviesOfCollection(Name, [Guid.NewGuid()]));
        Assert.Empty(_repository.GetMoviesOfCollection("Ocean", [_root.Id]));
    }

    [Fact]
    public async Task DateLastSaved_IsTheOnlyThingChanged()
    {
        var first = CreateMovie("a");
        var second = CreateMovie("b");
        await ApplyAsync(Save(first), Save(second));
        var date = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        await _repository.UpdateDateLastSavedAsync([first.Id], date, CancellationToken.None);

        using var context = CreateDbContext();
        Assert.Equal((date, "a"), (context.BaseItems.Single(e => e.Id.Equals(first.Id)).DateLastSaved, context.BaseItems.Single(e => e.Id.Equals(first.Id)).Name));
        Assert.NotEqual(date, context.BaseItems.Single(e => e.Id.Equals(second.Id)).DateLastSaved);
    }

    [Fact]
    public async Task CheckedItems_GetTheDateUnlessTheyAreWritten()
    {
        var (unchanged, written, deleted, other) = (CreateMovie("a"), CreateMovie("b"), CreateMovie("c"), CreateMovie("d"));
        await ApplyAsync(Save(unchanged), Save(written), Save(deleted), Save(other));
        var otherDate = GetDate(other);
        var date = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var newer = date.AddDays(1);
        written.DateLastSaved = newer;

        var plan = CreatePlan([Save(written) with { Kind = PersistenceOperationKind.Update }, Delete(deleted)]) with
        {
            CheckedItems = [unchanged.Id, written.Id, deleted.Id],
            CheckedUtc = date
        };
        await _repository.ApplyPersistencePlanAsync(plan, CancellationToken.None);
        Assert.Equal((date, newer, null, otherDate), (GetDate(unchanged), GetDate(written), GetDate(deleted), GetDate(other)));

        // A plan does not need an operation for that.
        await _repository.ApplyPersistencePlanAsync(plan with { Operations = [], CheckedUtc = newer }, CancellationToken.None);
        Assert.Equal((newer, newer, otherDate), (GetDate(unchanged), GetDate(written), GetDate(other)));

        DateTime? GetDate(Movie movie)
        {
            using var context = CreateDbContext();
            return context.BaseItems.SingleOrDefault(e => e.Id.Equals(movie.Id))?.DateLastSaved;
        }
    }

    protected override void Dispose(bool disposing)
    {
        BaseItem.LibraryManager = _previousLibraryManager!;
        BaseItem.ConfigurationManager = _previousConfigurationManager!;
        Video.RecordingsManager = _previousRecordingsManager!;
        base.Dispose(disposing);
    }

    private static PersistenceOperation Save(BaseItem item, EnrichedItem? source = null, params string[] keys)
        => new()
        {
            Kind = PersistenceOperationKind.Insert,
            ItemId = item.Id,
            Item = item,
            ParentId = item.ParentId,
            Source = source,
            UserDataKeys = keys
        };

    private static PersistenceOperation Delete(BaseItem item, Guid? replacementId = null)
        => new() { Kind = PersistenceOperationKind.Delete, ItemId = item.Id, Item = item, ReplacementId = replacementId };

    private static BoxSet CreateBoxSet(string name, params BaseItem[] items)
        => new()
        {
            Id = Guid.NewGuid(),
            Name = name,
            LinkedChildren = items.Select(i => new LinkedChild { ItemId = i.Id, Type = LinkedChildType.Manual }).ToArray()
        };

    private static EnrichedItem CreateSource(BaseItem item, string person)
        => new()
        {
            Source = new IdentifiedItem { Item = item },
            Item = item,
            WasProbed = true,
            People = [new PersonInfo { Name = person, Type = PersonKind.Actor }],
            MediaStreams = [new MediaStream { Index = 0, Type = MediaStreamType.Video, Codec = "h264" }],
            Chapters = [new ChapterInfo { Name = "Intro" }],
            Attachments = [new MediaAttachment { Index = 1, FileName = "font.ttf" }]
        };

    // As the scanner stores it.
    private static string GetPath(string path) => path.Replace('/', Path.DirectorySeparatorChar);

    private static T CreateFolder<T>(string path, Folder parent)
        where T : Folder, new()
        => new() { Id = Guid.NewGuid(), Name = Path.GetFileName(path), Path = GetPath("/media/movies/" + path), ParentId = parent.Id };

    private Movie CreateMovie(string name, Guid? id = null)
        => new() { Id = id ?? Guid.NewGuid(), Name = name, Path = GetPath($"/media/movies/{name}.mkv"), ParentId = _root.Id };

    private PersistencePlan CreatePlan(IReadOnlyList<PersistenceOperation> operations)
        => new() { LibraryId = _library.Id, Operations = operations.Select(o => o with { LibraryIds = [_library.Id] }).ToList() };

    private Task ApplyAsync(params PersistenceOperation[] operations) => _repository.ApplyPersistencePlanAsync(CreatePlan(operations), CancellationToken.None);

    private void AddUserData(Guid itemId, string key, int playCount)
    {
        using var context = CreateDbContext();
        context.UserData.Add(new UserData { ItemId = itemId, Item = null, UserId = _userId, User = null, CustomDataKey = key, PlayCount = playCount, Played = true });
        context.SaveChanges();
    }

    private List<Guid> GetLinks(Guid parentId)
    {
        using var context = CreateDbContext();
        return context.LinkedChildren.Where(l => l.ParentId.Equals(parentId)).OrderBy(l => l.SortOrder).Select(l => l.ChildId).ToList();
    }

    /// <summary>
    /// Counts the statements, except for those that write a tracked row. Entity Framework sends these one by one to SQLite.
    /// </summary>
    private sealed class CommandCounter : DbCommandInterceptor
    {
        public Action<string>? Executing { get; set; }

        public int Count { get; private set; }

        public void Reset() => Count = 0;

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Record(command, eventData);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Record(command, eventData);
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            Record(command, eventData);
            return result;
        }

        private void Record(DbCommand command, CommandEventData eventData)
        {
            Executing?.Invoke(command.CommandText);
            if (eventData.CommandSource != CommandSource.SaveChanges)
            {
                Count++;
            }
        }
    }
}
