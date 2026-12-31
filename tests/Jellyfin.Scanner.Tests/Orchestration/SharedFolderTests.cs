using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Aggregation.Stored;
using Jellyfin.Scanner.Orchestration.Pipeline;
using Jellyfin.Scanner.Orchestration.Queue;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Enrichment;
using Jellyfin.Scanner.Tests.Persistence;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Orchestration;

/// <summary>
/// A second library with a folder of the first one: the same folder, or one inside it. Like on the rest of the server, the folder
/// has the type of the first library that has its top folder, whichever of them is scanned. What is only in one of the libraries
/// stays out of the other. A folder is only scanned once: one inside another library's folder is a part of that library.
/// </summary>
[Collection(ServerHostTests.Name)]
public class SharedFolderTests
{
    private const string Film = "Sub/Film (2000)/Film (2000).mkv";
    private const string New = "Sub/New (2001)/New (2001).mkv";

    private static readonly string _views = Path.Combine(FixtureLibrary.MemoryRoot, "config", "root", "default");
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(20);
    private static readonly DateTime _added = new(2010, 5, 6, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(CollectionType.movies, "", CollectionType.movies)]
    [InlineData(CollectionType.movies, "Sub", CollectionType.movies)]
    [InlineData(CollectionType.movies, "", CollectionType.homevideos)]
    [InlineData(CollectionType.movies, "Sub", CollectionType.homevideos)]
    [InlineData(null, "Sub", CollectionType.homevideos)]
    public async Task AddedLibrary_KeepsWhatTheFirstStored(CollectionType? first, string folder, CollectionType second)
    {
        await using var host = await CreateAsync(first);
        var stored = host.GetSnapshot();

        await AddSecondAsync(host, folder, second);

        Assert.Equal(stored, host.GetSnapshot());
    }

    [Theory]
    [InlineData("", CollectionType.movies)]
    [InlineData("", CollectionType.homevideos)]
    [InlineData("Sub", CollectionType.homevideos)]
    public async Task FullScanOfTheSecondLibrary_KeepsWhatTheFirstStored(string folder, CollectionType type)
    {
        await using var host = await CreateAsync(CollectionType.movies);
        await AddSecondAsync(host, folder, type);
        host.AddFile(New);
        await ScanAsync(host, new ScanRequest { LibraryIds = [GetLibraryId(host, "First")] });
        var stored = host.GetSnapshot();

        await ScanAsync(host, new ScanRequest { Mode = ScanMode.ScanAll, LibraryIds = [GetLibraryId(host, "Second")] });

        Assert.Equal(stored, host.GetSnapshot());
    }

    [Theory]
    [InlineData("", CollectionType.homevideos)]
    [InlineData("Sub", CollectionType.homevideos)]
    public async Task NewFile_FoundByAScanOfAllLibraries_GetsTheTypeOfTheFirst(string folder, CollectionType type)
    {
        await using var host = await CreateAsync(CollectionType.movies);
        await AddSecondAsync(host, folder, type);
        host.AddFile(New);

        await ScanAsync(host, new ScanRequest());

        Assert.IsType<Movie>(Assert.Single(host.GetItems(), i => i.Path == host.GetPath(New)));
    }

    // The first library also has a folder of its own. Small folders are stored together, and either of them can come first.
    [Theory]
    [InlineData("A shared folder")]
    [InlineData("Shared folder")]
    public async Task RemovedLibrary_LeavesWhatIsOnlyInTheOther(string sharedFolder)
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("First", CollectionType.movies, Film));
        var shared = GetFolder(host, sharedFolder);
        var sharedFilm = Path.Combine(shared, "Shared (2002)", "Shared (2002).mkv");
        host.FileSystem.AddFile(sharedFilm, 777);
        host.FileSystem.AddShortcut(Path.Combine(_views, "First", "Shared.mblink"), shared);
        host.FileSystem.AddShortcut(Path.Combine(_views, "Second", "Second.mblink"), shared);
        host.FileSystem.AddFile(Path.Combine(_views, "Second", "movies.collection"));
        await host.LibraryManager.ValidateTopLibraryFolders(TestContext.Current.CancellationToken);

        await ScanAsync(host, new ScanRequest());

        Assert.Single(host.Plans.Results, r => r.Inserted.Count > 0);
        var film = host.GetItem<Movie>(Film).Id;
        Assert.Equal(new[] { host.GetPath(Film), sharedFilm }.Order(StringComparer.Ordinal), GetMovies(host, "First"));
        Assert.Equal([sharedFilm], GetMovies(host, "Second"));

        host.FileSystem.Remove(Path.Combine(_views, "Second"));
        await host.LibraryManager.ValidateTopLibraryFolders(TestContext.Current.CancellationToken);

        Assert.Equal(film, host.GetItem<Movie>(Film).Id);
    }

    // Without its own folder, a season is in the libraries of its series, and a series only in the one that was scanned.
    [Theory]
    [InlineData("A shared folder", "Dark/Season 1/Dark S01E01.mkv", "Firefly/Season 1/Firefly S01E01.mkv", 3)]
    [InlineData("Shared folder", "Dark/Season 1/Dark S01E01.mkv", "Firefly/Season 1/Firefly S01E01.mkv", 3)]
    [InlineData("A shared folder", "Dark/Dark S01E01.mkv", "Firefly/Firefly S01E01.mkv", 3)]
    [InlineData("Shared folder", "Dark/Dark S01E01.mkv", "Firefly/Firefly S01E01.mkv", 3)]
    [InlineData("A shared folder", "Dark S01E01.mkv", "Firefly S01E01.mkv", 1)]
    [InlineData("Shared folder", "Dark S01E01.mkv", "Firefly S01E01.mkv", 1)]
    public async Task RemovedLibrary_LeavesTheSeriesOfTheOther(string sharedFolder, string sharedFile, string file, int sharedCount)
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("First", CollectionType.tvshows, file));
        var shared = GetFolder(host, sharedFolder);
        host.FileSystem.AddFile(Path.Combine(shared, sharedFile), 777);
        host.FileSystem.AddShortcut(Path.Combine(_views, "First", "Shared.mblink"), shared);
        host.FileSystem.AddShortcut(Path.Combine(_views, "Second", "Second.mblink"), shared);
        host.FileSystem.AddFile(Path.Combine(_views, "Second", "tvshows.collection"));
        await host.LibraryManager.ValidateTopLibraryFolders(TestContext.Current.CancellationToken);

        await ScanAsync(host, new ScanRequest());

        var episode = host.GetItem<Episode>(file);
        Guid[] own = [episode.SeriesId, episode.SeasonId, episode.Id];
        Assert.Equal(6, GetItemIds(host, "First").Count);
        Assert.Equal(sharedCount, GetItemIds(host, "Second").Count);
        Assert.Empty(GetItemIds(host, "Second").Intersect(own));

        host.FileSystem.Remove(Path.Combine(_views, "Second"));
        await host.LibraryManager.ValidateTopLibraryFolders(TestContext.Current.CancellationToken);

        Assert.Empty(own.Except(host.GetItems().Select(i => i.Id)));
    }

    // Series are only grouped if they are in the same libraries, so the second library makes one series into two.
    [Theory]
    [InlineData("A shared folder", true, true, ScanMode.ScanChanged)]
    [InlineData("A shared folder", true, false, ScanMode.ScanChanged)]
    [InlineData("Shared folder", true, true, ScanMode.ScanChanged)]
    [InlineData("Shared folder", false, true, ScanMode.ScanChanged)]
    [InlineData("A shared folder", true, true, ScanMode.ScanAll)]
    [InlineData("A shared folder", false, true, ScanMode.ScanAll)]
    [InlineData("A shared folder", false, false, ScanMode.ScanAll)]
    [InlineData("Shared folder", false, false, ScanMode.ScanAll)]
    public async Task RemovedLibrary_LeavesTheOtherFolderOfAGroupedSeries(string sharedFolder, bool hasNewEpisode, bool hasNewSharedEpisode, ScanMode mode)
    {
        const string Series = "Firefly [tvdbid=1]";
        const string SharedSeries = "Firefly (2002) [tvdbid=1]";
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("First", CollectionType.tvshows, Series + "/Season 1/Firefly S01E01.mkv"));
        var shared = GetFolder(host, sharedFolder);
        host.FileSystem.AddFile(Path.Combine(shared, SharedSeries, "Season 2", "Firefly S02E01.mkv"), 700);
        host.FileSystem.AddShortcut(Path.Combine(_views, "First", "Shared.mblink"), shared);
        await UpdateLibrariesAsync();
        await ScanAsync(host, new ScanRequest());
        Assert.Single(host.GetItems().OfType<Series>());
        var first = host.GetItem<Episode>(Series + "/Season 1/Firefly S01E01.mkv").Id;

        host.FileSystem.AddShortcut(Path.Combine(_views, "Second", "Second.mblink"), shared);
        host.FileSystem.AddFile(Path.Combine(_views, "Second", "tvshows.collection"));
        if (hasNewEpisode)
        {
            host.AddFile(Series + "/Season 1/Firefly S01E02.mkv", 900);
        }

        if (hasNewSharedEpisode)
        {
            host.FileSystem.AddFile(Path.Combine(shared, SharedSeries, "Season 2", "Firefly S02E02.mkv"), 800);
        }

        await UpdateLibrariesAsync();
        await ScanAsync(host, new ScanRequest { Mode = mode });
        host.FileSystem.Remove(Path.Combine(_views, "Second"));
        await UpdateLibrariesAsync();

        var items = host.GetItems();
        var episodes = items.OfType<Episode>().Where(e => e.ParentIndexNumber == 1).ToList();
        Assert.Equal(hasNewEpisode ? 2 : 1, episodes.Count);
        Assert.Contains(episodes, e => e.Id.Equals(first));
        Assert.All(episodes, e => Assert.Equal(2, items.Count(i => i.Id.Equals(e.SeriesId) || i.Id.Equals(e.SeasonId))));

        async Task UpdateLibrariesAsync()
        {
            await host.LibraryManager.ValidateTopLibraryFolders(TestContext.Current.CancellationToken);
            foreach (var library in host.LibraryManager.GetUserRootFolder().Children.OfType<CollectionFolder>())
            {
                var options = host.LibraryManager.GetLibraryOptions(library);
                options.EnableAutomaticSeriesGrouping = true;
                library.UpdateLibraryOptions(options);
            }
        }
    }

    // The plan for one library then changes an item of the other one.
    [Fact]
    public async Task LinkedVersionOfAnotherLibrary_StaysThere()
    {
        const string Version = "Film (2000)/Film (2000) - 4K.mkv";
        await using var host = await CreateAsync(CollectionType.movies);
        var other = GetFolder(host, "Other");
        var versionPath = Path.GetFullPath(Version, other);
        host.FileSystem.AddFile(versionPath, 777);
        host.FileSystem.AddShortcut(Path.Combine(_views, "Second", "Second.mblink"), other);
        host.FileSystem.AddFile(Path.Combine(_views, "Second", "movies.collection"));
        await host.LibraryManager.ValidateTopLibraryFolders(TestContext.Current.CancellationToken);
        host.AddFile(New);
        await ScanAsync(host, new ScanRequest());

        // What VideosController does if a user merges two versions.
        var primary = host.GetItem<Movie>(Film);
        var version = host.GetItems().OfType<Movie>().Single(m => m.Path == versionPath);
        version.SetPrimaryVersionId(primary.Id);
        primary.LinkedAlternateVersions = [new LinkedChild { ItemId = version.Id, Type = LinkedChildType.LinkedAlternateVersion }];
        host.Save(version, primary);

        host.Remove(Film);
        await ScanAsync(host, new ScanRequest());

        Assert.Null(host.GetItems().OfType<Movie>().Single(m => m.Id.Equals(version.Id)).PrimaryVersionId);
        Assert.Equal([host.GetPath(New)], GetMovies(host, "First"));
        Assert.Equal([version.Path], GetMovies(host, "Second"));
    }

    // Nobody but the user has these. The other library must not take the items for new ones, also if it comes first in the list,
    // which is sorted by name.
    [Theory]
    [InlineData("Second", "", false, ScanMode.ScanChanged)]
    [InlineData("Second", "", true, ScanMode.ScanChanged)]
    [InlineData("Second", "Sub", false, ScanMode.ScanChanged)]
    [InlineData("Second", "Sub", true, ScanMode.ScanChanged)]
    [InlineData("Second", "", false, ScanMode.ScanAll)]
    [InlineData("Second", "Sub", true, ScanMode.ScanAll)]
    [InlineData("Action", "", false, ScanMode.ScanChanged)]
    [InlineData("Action", "", true, ScanMode.ScanChanged)]
    [InlineData("Action", "Sub", true, ScanMode.ScanChanged)]
    public async Task AddedLibrary_KeepsWhatAUserHasEdited(string name, string folder, bool scansAll, ScanMode mode)
    {
        await using var host = await CreateAsync(CollectionType.movies);
        var id = Edit(host);

        AddLibrary(host, name, folder, CollectionType.movies);
        await UpdateAsync(host);
        await ScanAsync(host, new ScanRequest { Mode = mode, LibraryIds = scansAll ? [] : [GetLibraryId(host, name)] });

        AssertEdited(host, id);
    }

    // The older library is not always the one that has the items.
    [Theory]
    [InlineData("Action")]
    [InlineData("Second")]
    public async Task FolderAddedToAnOlderLibrary_KeepsWhatAUserHasEdited(string name)
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("First", CollectionType.movies, Film));
        var other = Path.Combine(GetFolder(host, "Other"), "Other (2003)", "Other (2003).mkv");
        host.FileSystem.AddFile(other, 777);
        AddLibrary(host, name, "../Other", CollectionType.movies);
        await UpdateAsync(host);
        await ScanAsync(host, new ScanRequest());
        var id = Edit(host);

        host.FileSystem.AddShortcut(Path.Combine(_views, name, "Shared.mblink"), host.Library.RootPath);
        await UpdateAsync(host);
        host.AddFile(New);
        await ScanAsync(host, new ScanRequest());

        AssertEdited(host, id);
        Assert.Contains(host.GetPath(New), GetMovies(host, "First"));
        Assert.Equal(new[] { host.GetPath(New), other }.Order(StringComparer.Ordinal), GetMovies(host, name).Where(p => p != host.GetPath(Film)));
    }

    // To a library for shows, the folder is a series and not a plain folder.
    [Theory]
    [InlineData(CollectionType.tvshows, "Anime/Naruto/Season 1/Naruto S01E01.mkv\nFirefly/Season 1/Firefly S01E01.mkv", "Anime")]
    [InlineData(CollectionType.music, "Band/Album/1.mp3\nOther/Album/1.mp3", "Band")]
    [InlineData(CollectionType.homevideos, "Trip/1.jpg\nTrip/Day 1/a.mp4", "Trip")]
    [InlineData(CollectionType.movies, Film, "Sub")]
    public async Task InnerLibrary_OnlyShowsWhatTheOuterOneHas(CollectionType type, string files, string folder)
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("First", type, files));
        await host.ScanAsync();
        var stored = host.GetSnapshot();

        AddLibrary(host, "Second", folder, type);
        await UpdateAsync(host);
        await ScanAsync(host, new ScanRequest());
        await ScanAsync(host, new ScanRequest { Mode = ScanMode.ScanAll, LibraryIds = [GetLibraryId(host, "Second")] });

        Assert.Equal(stored, host.GetSnapshot());
        Assert.Equal(host.GetItems().Single(i => i.Path == host.GetPath(folder)).Id, Assert.Single(GetLibrary(host, "Second").GetPhysicalFolders()).Id);
        Assert.NotEmpty(GetLibrary(host, "Second").Children);
        Assert.Empty(GetItemIds(host, "Second"));
    }

    // Both are new, so nobody knows the inner folder when the scan starts.
    [Theory]
    [InlineData(CollectionType.movies, Film, "Sub")]
    [InlineData(CollectionType.tvshows, "Anime/Naruto/Season 1/Naruto S01E01.mkv", "Anime")]
    public async Task InnerLibrary_ShowsItsFolderAfterTheFirstScan(CollectionType type, string files, string folder)
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("First", type, files));
        host.GetService<ScanLibraries>().UpdateLibraryFolders = host.LibraryManager.ValidateTopLibraryFolders;
        AddLibrary(host, "Second", folder, type);

        await ScanAsync(host, new ScanRequest());

        Assert.NotEmpty(GetLibrary(host, "Second").Children);
    }

    // With the photo, the folder is another item.
    [Fact]
    public async Task InnerLibrary_ShowsItsFolderAfterThatBecameSomethingElse()
    {
        const string Photo = "Trip/IMG_1.jpg";
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("First", CollectionType.homevideos, "Trip/Day 1/a.mp4\nTrip/Day 1/b.mp4"));
        host.GetService<ScanLibraries>().UpdateLibraryFolders = host.LibraryManager.ValidateTopLibraryFolders;
        AddLibrary(host, "Second", "Trip", CollectionType.homevideos);
        await ScanAsync(host, new ScanRequest());

        host.AddFile(Photo);
        await ScanAsync(host, new ScanRequest { Mode = ScanMode.ScanPaths, RootPaths = [host.GetPath(Photo)] });

        Assert.IsType<PhotoAlbum>(Assert.Single(GetLibrary(host, "Second").GetPhysicalFolders()));
        Assert.Contains(host.GetPath(Photo), GetLibrary(host, "Second").Children.Select(i => i.Path));
    }

    // Such as a folder with the name of one for extras. There is nothing that the library could show, but that is no error.
    [Fact]
    public async Task InnerLibrary_WhoseFolderTheOuterOneLeavesOut_IsEmpty()
    {
        var rule = new Mock<IScanIgnoreRule>();
        rule.Setup(r => r.Name).Returns("Outer library");
        rule.Setup(r => r.ShouldIgnore(It.IsAny<FileSystemMetadata>(), It.IsAny<ScanContext>()))
            .Returns((FileSystemMetadata f, ScanContext c) => f.Name == "Sub" && c.Root.Path.EndsWith("First", StringComparison.Ordinal));
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("First", CollectionType.movies, Film), s => s.AddSingleton(rule.Object));
        AddLibrary(host, "Second", "Sub", CollectionType.movies);
        await UpdateAsync(host);

        await ScanAsync(host, new ScanRequest());
        await ScanAsync(host, new ScanRequest { LibraryIds = [GetLibraryId(host, "Second")] });

        Assert.Empty(GetLibrary(host, "Second").Children);
        Assert.DoesNotContain(host.GetPath(Film), host.GetItems().Select(i => i.Path));
    }

    // The library that has the folder is scanned as well, and nobody else may scan it at the same time.
    [Theory]
    [InlineData("")]
    [InlineData("Sub")]
    public async Task ScanOfOneLibrary_IncludesTheOneThatHasItsFolder(string folder)
    {
        await using var host = await CreateAsync(CollectionType.movies);
        AddLibrary(host, "Second", folder, CollectionType.movies);
        AddLibrary(host, "Third", "../Third", CollectionType.movies);
        host.FileSystem.AddFile(Path.Combine(GetFolder(host, "Third"), "Third (2003)", "Third (2003).mkv"), 777);
        await UpdateAsync(host);
        var (first, second, third) = (GetLibraryId(host, "First"), GetLibraryId(host, "Second"), GetLibraryId(host, "Third"));
        host.AddFile(New);
        host.Remove(Film);

        var libraries = host.GetService<ScanLibraries>();
        Assert.Equal(new[] { first, second }.Order(), libraries.GetIds(new ScanRequest { LibraryIds = [second] }).Order());
        Assert.Equal(new[] { first, second }.Order(), libraries.GetIds(new ScanRequest { Mode = ScanMode.ScanPaths, LibraryIds = [second], RootPaths = [host.GetPath(New)] }).Order());
        Assert.Equal([third], libraries.GetIds(new ScanRequest { LibraryIds = [third] }));

        await ScanAsync(host, new ScanRequest { LibraryIds = [second] });

        Assert.Equal([host.GetPath(New)], GetMovies(host, "First"));
        Assert.Empty(GetMovies(host, "Third"));
    }

    // The other library scans the folder, but nobody has asked for the rest of that library. It would lose what users have edited.
    [Theory]
    [InlineData("Sub")]
    [InlineData("../Shared")]
    public async Task ReplacingTheMetadataOfOneLibrary_LeavesTheRestOfTheOther(string folder)
    {
        const string Rest = "Other (2003)/Other (2003).mkv";
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("First", CollectionType.movies, Film + "\n" + Rest));
        var shared = Path.Combine(GetFolder(host, "Shared"), "Shared (2002)", "Shared (2002).mkv");
        host.FileSystem.AddFile(shared, 777);
        host.FileSystem.AddShortcut(Path.Combine(_views, "First", "Shared.mblink"), GetFolder(host, "Shared"));
        AddLibrary(host, "Second", folder, CollectionType.movies);
        await UpdateAsync(host);
        await ScanAsync(host, new ScanRequest());
        foreach (var movie in host.GetItems().OfType<Movie>())
        {
            movie.Overview = "Edited";
            host.Save(movie);
            host.Library.SetMetadata(movie.Path, i => i.Overview = "From the provider");
        }

        await ScanAsync(host, new ScanRequest
        {
            Mode = ScanMode.ScanAll,
            LibraryIds = [GetLibraryId(host, "Second")],
            RefreshOptions = new ScanRefreshOptions { MetadataRefreshMode = MetadataRefreshMode.FullRefresh, ReplaceAllMetadata = true }
        });

        var isReplaced = host.GetItems().OfType<Movie>().ToDictionary(m => m.Path, m => m.Overview != "Edited");
        Assert.Equal((folder == "Sub", false, folder != "Sub"), (isReplaced[host.GetPath(Film)], isReplaced[host.GetPath(Rest)], isReplaced[shared]));
    }

    // A drive that is not there looks like this. Only a scan of the outer library may take the folder for deleted.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScanOfALibraryWhoseFolderIsGone_ChangesNothing(bool replacesAll)
    {
        const string Rest = "Other (2003).mkv";
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("First", CollectionType.movies, Film + "\n" + Rest));
        AddLibrary(host, "Second", "Sub", CollectionType.movies);
        await UpdateAsync(host);
        await ScanAsync(host, new ScanRequest());
        foreach (var movie in host.GetItems().OfType<Movie>())
        {
            movie.Overview = "Edited";
            host.Save(movie);
            host.Library.SetMetadata(movie.Path, i => i.Overview = "From the provider");
        }

        host.FileSystem.Remove(host.GetPath("Sub"));
        await ScanAsync(host, new ScanRequest
        {
            Mode = replacesAll ? ScanMode.ScanAll : ScanMode.ScanChanged,
            LibraryIds = [GetLibraryId(host, "Second")],
            RefreshOptions = replacesAll ? new ScanRefreshOptions { MetadataRefreshMode = MetadataRefreshMode.FullRefresh, ReplaceAllMetadata = true } : ScanRefreshOptions.Default
        });

        Assert.Equal(["Edited", "Edited"], host.GetItems().OfType<Movie>().Select(m => m.Overview));
    }

    // It is not a disc for its library, and not for the outer one either, because that has it as a folder like any other.
    [Theory]
    [InlineData("BDMV")]
    [InlineData("VIDEO_TS")]
    public async Task InnerLibrary_WithTheNameOfADiscFolder_IsScanned(string folder)
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("First", CollectionType.movies, folder + "/Film (2000)/Film (2000).mkv"));
        AddLibrary(host, "Second", folder, CollectionType.movies);
        await UpdateAsync(host);
        await ScanAsync(host, new ScanRequest());
        var added = folder + "/New (2001)/New (2001).mkv";
        host.AddFile(added);

        await ScanAsync(host, new ScanRequest { LibraryIds = [GetLibraryId(host, "Second")] });

        Assert.Contains(host.GetPath(added), host.GetItems().Select(i => i.Path));
    }

    // The season has no path that tells that it is not in the folder.
    [Fact]
    public async Task ReplacingTheMetadataOfOneLibrary_LeavesSeasonsWithoutAFolderInTheOther()
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("First", CollectionType.tvshows, "Dark/Dark S01E01.mkv"));
        host.FileSystem.AddFile(Path.Combine(GetFolder(host, "Shared"), "Firefly", "Firefly S01E01.mkv"), 777);
        host.FileSystem.AddShortcut(Path.Combine(_views, "First", "Shared.mblink"), GetFolder(host, "Shared"));
        AddLibrary(host, "Second", "../Shared", CollectionType.tvshows);
        await UpdateAsync(host);
        await ScanAsync(host, new ScanRequest());

        // Due for a refresh, as if an error had kept it from being refreshed.
        var season = Assert.Single(host.GetItems().OfType<Season>(), s => s.SeriesName == "Dark");
        (season.Overview, season.DateLastRefreshed) = ("Edited", default);
        host.Save(season);
        host.Plans.Clear();

        await ScanAsync(host, new ScanRequest
        {
            Mode = ScanMode.ScanAll,
            LibraryIds = [GetLibraryId(host, "Second")],
            RefreshOptions = new ScanRefreshOptions { MetadataRefreshMode = MetadataRefreshMode.FullRefresh, ReplaceAllMetadata = true }
        });

        Assert.DoesNotContain(host.Plans.Results.SelectMany(r => r.Plan.Operations.Select(o => o.ItemId).Concat(r.Plan.CheckedItems)), id => id.Equals(season.Id));
        Assert.Equal("Edited", host.GetItems().Single(i => i.Id.Equals(season.Id)).Overview);
    }

    // The series, artist or folder around it is scanned as well, but it is only in the outer library.
    [Theory]
    [InlineData(CollectionType.tvshows, "Naruto/Season 1/Naruto S01E01.mkv\nNaruto/Season 2/Naruto S02E01.mkv", "Naruto/Season 2")]
    [InlineData(CollectionType.tvshows, "Naruto/Naruto S01E01.mkv\nNaruto/More/Naruto S01E02.mkv", "Naruto/More")]
    [InlineData(CollectionType.tvshows, "Anime/Naruto/Season 1/Naruto S01E01.mkv\nAnime/Dark/Season 1/Dark S01E01.mkv", "Anime/Naruto")]
    [InlineData(CollectionType.music, "Band/First/1.mp3\nBand/Second/1.mp3", "Band/Second")]
    [InlineData(CollectionType.homevideos, "Trip/1.jpg\nTrip/Day 1/a.mp4\nTrip/Day 1/b.mp4", "Trip/Day 1")]
    [InlineData(CollectionType.movies, "Films/Sub/Film (2000)/Film (2000).mkv\nFilms/Other (2001)/Other (2001).mkv", "Films/Sub")]
    public async Task ReplacingTheMetadataOfTheInnerLibrary_LeavesWhatIsAroundIt(CollectionType type, string files, string folder)
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("First", type, files));
        AddLibrary(host, "Second", folder, type);
        await UpdateAsync(host);
        await ScanAsync(host, new ScanRequest());
        EditAll(host);

        await ScanAsync(host, ReplaceAll(host, "Second"));

        var inner = host.GetPath(folder);
        var items = host.GetItems().Where(i => !StoredItemDescriber.IsLibraryFolder(i)).ToLookup(i => i.Path == inner || i.Path?.StartsWith(inner + Path.DirectorySeparatorChar, StringComparison.Ordinal) == true);
        Assert.All(items[false], i => Assert.Equal("Edited", i.Overview));
        Assert.Equal(items[true].Select(i => i.Id).Order(), GetWrittenIds(host));
    }

    // An album is refreshed with its songs, but it was not asked for, and what is found online would replace what somebody has edited.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefreshOfADisc_KeepsWhatAUserHasEditedInTheAlbum(bool replacesAll)
    {
        var online = new FakeRemoteProvider<MusicAlbum, AlbumInfo>("Online", _ => new MetadataResult<MusicAlbum> { HasMetadata = true, Item = new MusicAlbum { Overview = "From the provider" } });
        await using var host = await PersistenceHost.CreateAsync(
            new FixtureLibrary("First", CollectionType.music, "Band/Album/CD 1/1.mp3\nBand/Album/CD 2/2.mp3"),
            s => s.AddSingleton<IMetadataProvider>(online));
        AddLibrary(host, "Second", "Band/Album/CD 2", CollectionType.music);
        await UpdateAsync(host);
        await ScanAsync(host, new ScanRequest());
        var album = host.GetItem<MusicAlbum>("Band/Album");
        Assert.Equal("From the provider", album.Overview);
        album.Overview = "Edited";
        host.Save(album);
        var request = ReplaceAll(host, "Second");

        await ScanAsync(host, request with { RefreshOptions = request.RefreshOptions with { ReplaceAllMetadata = replacesAll, ReplaceAllImages = replacesAll } });

        Assert.Equal("Edited", host.GetItem<MusicAlbum>("Band/Album").Overview);
    }

    // Nothing is around it, and the series has no folder that tells where it is.
    [Theory]
    [InlineData("")]
    [InlineData("Anime")]
    public async Task ReplacingTheMetadataOfOneLibrary_IncludesSeriesWithoutAFolder(string folder)
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("First", CollectionType.tvshows, Path.Combine(folder, "Naruto S01E01.mkv")));
        AddLibrary(host, "Second", folder, CollectionType.tvshows);
        await UpdateAsync(host);
        await ScanAsync(host, new ScanRequest());
        EditAll(host);

        await ScanAsync(host, ReplaceAll(host, "Second"));

        Assert.Single(host.GetItems().OfType<Series>());
        Assert.Equal(host.GetItems().Where(i => !StoredItemDescriber.IsLibraryFolder(i)).Select(i => i.Id).Order(), GetWrittenIds(host));
    }

    // The outer library has one root for each of them. A box set without media is not found as a file.
    [Theory]
    [InlineData("A", "B")]
    [InlineData("B", "A")]
    public async Task ReplacingTheMetadataOfALibraryWithTwoFolders_IncludesBoth(string boxSetFolder, string folder)
    {
        var files = $"{boxSetFolder}/Set [boxset]/collection.xml\n{boxSetFolder}/One (2001)/One (2001).mkv\n{folder}/Two (2002)/Two (2002).mkv\nOther (2003)/Other (2003).mkv";
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("First", CollectionType.movies, files));
        AddLibrary(host, "Second", "A", CollectionType.movies);
        host.FileSystem.AddShortcut(Path.Combine(_views, "Second", "B.mblink"), host.GetPath("B"));
        await UpdateAsync(host);
        await ScanAsync(host, new ScanRequest());
        EditAll(host);

        await ScanAsync(host, ReplaceAll(host, "Second"));

        var edited = host.GetItems().Where(i => i is Movie or BoxSet && i.Overview == "Edited").Select(i => i.Path);
        Assert.Equal([host.GetPath("Other (2003)/Other (2003).mkv")], edited);
        Assert.Single(host.GetItems().OfType<BoxSet>());
    }

    // The outer library also shares a folder with a third one, which has nothing to do with the inner one.
    [Fact]
    public async Task ScanOfTheInnerLibrary_LeavesOtherLibrariesThatShareAFolderWithTheOuterOne()
    {
        await using var host = await CreateAsync(CollectionType.movies);
        var third = GetFolder(host, "Third");
        host.FileSystem.AddFile(Path.Combine(third, "Films", "Old (2002)", "Old (2002).mkv"), 777);
        host.FileSystem.AddShortcut(Path.Combine(_views, "First", "Films.mblink"), Path.Combine(third, "Films"));
        AddLibrary(host, "Second", "Sub", CollectionType.movies);
        AddLibrary(host, "Third", "../Third", CollectionType.movies);
        await UpdateAsync(host);
        await ScanAsync(host, new ScanRequest());
        var added = Path.Combine(third, "New (2003)", "New (2003).mkv");
        host.FileSystem.AddFile(added, 778);
        host.AddFile(New);

        var request = new ScanRequest { LibraryIds = [GetLibraryId(host, "Second")] };
        var libraries = host.GetService<ScanLibraries>();
        Assert.Subset(libraries.GetIds(request).ToHashSet(), libraries.Get(request.LibraryIds).Select(l => l.Id).ToHashSet());
        await ScanAsync(host, request);

        var paths = host.GetItems().Select(i => i.Path).ToList();
        Assert.Contains(host.GetPath(New), paths);
        Assert.DoesNotContain(added, paths);
    }

    // The scan of the inner library needs the outer one, but does not scan all of it.
    [Fact]
    public async Task ScanOfTheInnerLibrary_DoesNotReplaceOneOfTheOuterOne()
    {
        await using var host = await CreateAsync(CollectionType.movies);
        AddLibrary(host, "Second", "Sub", CollectionType.movies);
        AddLibrary(host, "Same", string.Empty, CollectionType.movies);
        await UpdateAsync(host);
        var libraries = host.GetService<ScanLibraries>();
        var inner = Create(new ScanRequest { LibraryIds = [GetLibraryId(host, "Second")] }, 1);
        var outer = Create(new ScanRequest { LibraryIds = [GetLibraryId(host, "First")] }, 2);
        var path = Create(new ScanRequest { Mode = ScanMode.ScanPaths, RootPaths = [host.GetPath("Other (2003)")] }, 3);

        Assert.Null(RequestMerger.Merge(inner, outer));
        Assert.Null(RequestMerger.Merge(inner, path));
        Assert.True(inner.ConflictsWith(outer));
        Assert.NotNull(RequestMerger.Merge(outer, Create(outer.Request, 4)));
        Assert.NotNull(RequestMerger.Merge(inner, Create(inner.Request, 4)));
        Assert.NotNull(RequestMerger.Merge(Create(new ScanRequest(), 5), inner));

        QueuedScan Create(ScanRequest request, long sequence)
            => new() { Request = request, LibraryIds = libraries.GetIds(request), ItemIds = [], Waiters = [], Sequence = sequence };
    }

    // The path is stored as somebody has typed it. It is not inside itself.
    [Fact]
    public async Task FolderWithASeparatorAtTheEnd_IsScanned()
    {
        await using var host = await CreateAsync(CollectionType.movies);
        var film = Path.Combine(GetFolder(host, "Other"), "Other (2003)", "Other (2003).mkv");
        host.FileSystem.AddFile(film, 777);
        host.FileSystem.AddShortcut(Path.Combine(_views, "Second", "Second.mblink"), GetFolder(host, "Other") + Path.DirectorySeparatorChar);
        host.FileSystem.AddFile(Path.Combine(_views, "Second", "movies.collection"));
        await UpdateAsync(host);
        Assert.EndsWith(Path.DirectorySeparatorChar.ToString(), GetLibrary(host, "Second").PhysicalLocations.Last(), StringComparison.Ordinal);

        await ScanAsync(host, new ScanRequest());

        Assert.Equal([film], GetMovies(host, "Second"));
    }

    // The outer library has nothing in the folder. Looking for it again lists the folders of all libraries, so not after every change.
    [Fact]
    public async Task InnerLibraryWithoutAFolder_DoesNotUpdateTheLibrariesAfterEachChange()
    {
        await using var host = await CreateAsync(CollectionType.movies);
        host.FileSystem.AddDirectory(host.GetPath("Empty"));
        AddLibrary(host, "Second", "Empty", CollectionType.movies);
        await UpdateAsync(host);
        var updates = 0;
        host.GetService<ScanLibraries>().UpdateLibraryFolders = _ =>
        {
            updates++;
            return Task.CompletedTask;
        };

        host.AddFile(Film, 4321);
        await ScanAsync(host, new ScanRequest { Mode = ScanMode.ScanPaths, RootPaths = [host.GetPath(Film)] });
        Assert.Equal(0, updates);

        host.AddFile("Empty/New (2001)/New (2001).mkv");
        await ScanAsync(host, new ScanRequest { Mode = ScanMode.ScanPaths, RootPaths = [host.GetPath("Empty/New (2001)")] });
        Assert.Equal(1, updates);
    }

    // Nothing in the plan of a scan tells that a folder is empty if somebody else has deleted what was in it.
    [Fact]
    public async Task ScanOfTheInnerLibrary_DeletesItsEmptyFolders()
    {
        const string Inner = "Sub/Series/Film (2000)/Film (2000).mkv";
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("First", CollectionType.movies, Inner + "\nSub/Other (2003)/Other (2003).mkv"));
        await host.ScanAsync();
        AddLibrary(host, "Second", "Sub", CollectionType.movies);
        await UpdateAsync(host);
        host.LibraryManager.DeleteItem(host.GetItem<Movie>(Inner), new DeleteOptions { DeleteFileLocation = false });
        host.FileSystem.Remove(host.GetPath("Sub/Series"));
        Assert.Contains(host.GetPath("Sub/Series"), host.GetItems().Select(i => i.Path));

        await ScanAsync(host, new ScanRequest { LibraryIds = [GetLibraryId(host, "Second")] });

        Assert.DoesNotContain(host.GetPath("Sub/Series"), host.GetItems().Select(i => i.Path));
    }

    // Everything that is linked to a library is deleted with it.
    [Fact]
    public async Task RemovedInnerLibrary_LeavesTheItems()
    {
        await using var host = await CreateAsync(CollectionType.movies);
        AddLibrary(host, "Second", "Sub", CollectionType.movies);
        await UpdateAsync(host);
        host.AddFile(New);
        await ScanAsync(host, new ScanRequest { Mode = ScanMode.ScanAll });
        var id = Edit(host);
        var added = host.GetItem<Movie>(New).Id;

        host.FileSystem.Remove(Path.Combine(_views, "Second"));
        await UpdateAsync(host);

        AssertEdited(host, id);
        Assert.Equal(added, host.GetItem<Movie>(New).Id);
    }

    // The folder is then the only one.
    [Fact]
    public async Task RemovedOuterLibrary_LeavesTheFolderToTheInnerOne()
    {
        await using var host = await CreateAsync(CollectionType.movies);
        AddLibrary(host, "Second", "Sub", CollectionType.movies);
        await UpdateAsync(host);
        await ScanAsync(host, new ScanRequest());

        host.FileSystem.Remove(Path.Combine(_views, "First"));
        await UpdateAsync(host);
        await ScanAsync(host, new ScanRequest());

        Assert.Equal([host.GetPath(Film)], GetMovies(host, "Second"));
    }

    [Fact]
    public async Task RefreshOfTheInnerLibrary_RefreshesItsItems()
    {
        await using var host = await CreateAsync(CollectionType.movies);
        AddLibrary(host, "Second", "Sub", CollectionType.movies);
        await UpdateAsync(host);
        await ScanAsync(host, new ScanRequest());
        host.Library.SetMetadata(Film, i => i.Overview = "Refreshed");

        await ScanAsync(host, new ScanRequest
        {
            Mode = ScanMode.EnrichMetadata,
            ItemIds = [GetLibraryId(host, "Second")],
            RefreshOptions = new ScanRefreshOptions { MetadataRefreshMode = MetadataRefreshMode.FullRefresh, ReplaceAllMetadata = true }
        });

        Assert.Equal("Refreshed", host.GetItem<Movie>(Film).Overview);
    }

    // It would be scanned twice at the same time.
    [Fact]
    public async Task LibraryWithAFolderAndOneInsideIt_HasOneRoot()
    {
        await using var host = await CreateAsync(CollectionType.movies);
        host.FileSystem.AddShortcut(Path.Combine(_views, "First", "Inner.mblink"), host.GetPath("Sub"));
        await UpdateAsync(host);

        var roots = host.GetService<ScanLibraries>().Get([]).SelectMany(l => l.Roots).Select(r => r.Path);
        Assert.Equal([host.Library.RootPath], roots.Where(p => !p.StartsWith(_views, StringComparison.Ordinal)));
    }

    // Next to the folder of the first library.
    private static string GetFolder(PersistenceHost host, string name) => Path.Combine(Path.GetDirectoryName(host.Library.RootPath)!, name);

    private static List<string> GetMovies(PersistenceHost host, string library)
        => host.LibraryManager.GetItemList(new InternalItemsQuery { AncestorIds = [GetLibraryId(host, library)], IncludeItemTypes = [BaseItemKind.Movie] })
            .Select(i => i.Path)
            .Order(StringComparer.Ordinal)
            .ToList();

    private static IReadOnlyList<Guid> GetItemIds(PersistenceHost host, string library)
        => host.LibraryManager.GetItemIds(new InternalItemsQuery { AncestorIds = [GetLibraryId(host, library)], GroupByPresentationUniqueKey = false });

    private static async Task<PersistenceHost> CreateAsync(CollectionType? type)
    {
        var host = await PersistenceHost.CreateAsync(new FixtureLibrary("First", type, Film));
        await host.ScanAsync();
        return host;
    }

    // What the server does when a library is added: it stores the library, then scans it.
    private static async Task AddSecondAsync(PersistenceHost host, string folder, CollectionType type)
    {
        AddLibrary(host, "Second", folder, type);
        await UpdateAsync(host);
        await ScanAsync(host, new ScanRequest { LibraryIds = [GetLibraryId(host, "Second")] });
    }

    private static void AddLibrary(PersistenceHost host, string name, string folder, CollectionType type)
    {
        host.FileSystem.AddShortcut(Path.Combine(_views, name, name + ".mblink"), Path.GetFullPath(Path.Combine(host.GetPath(string.Empty), folder)));
        host.FileSystem.AddFile(Path.Combine(_views, name, type + ".collection"));
    }

    private static Task UpdateAsync(PersistenceHost host) => host.LibraryManager.ValidateTopLibraryFolders(TestContext.Current.CancellationToken);

    private static Guid Edit(PersistenceHost host)
    {
        var film = host.GetItem<Movie>(Film);
        (film.Name, film.Overview, film.IsLocked, film.LockedFields, film.DateCreated) = ("My Film", "Edited", true, [MetadataField.Name], _added);
        host.Save(film);
        return film.Id;
    }

    private static void AssertEdited(PersistenceHost host, Guid id)
    {
        var film = host.GetItem<Movie>(Film);
        Assert.Equal((id, "My Film", "Edited", true, _added), (film.Id, film.Name, film.Overview, film.IsLocked, film.DateCreated));
        Assert.Equal([MetadataField.Name], film.LockedFields);
    }

    // Everything in the libraries, and the provider has something else for it. It does not know all types, but a scan writes each item it replaces.
    private static void EditAll(PersistenceHost host)
    {
        foreach (var item in host.GetItems().Where(i => !StoredItemDescriber.IsLibraryFolder(i)))
        {
            item.Overview = "Edited";
            host.Save(item);
            if (item.Path is { } path)
            {
                host.Library.SetMetadata(path, i => i.Overview = "From the provider");
            }
        }

        host.Plans.Clear();
    }

    private static IEnumerable<Guid> GetWrittenIds(PersistenceHost host)
        => host.Plans.Results.SelectMany(r => r.Plan.Operations).Select(o => o.ItemId).Distinct().Order();

    private static ScanRequest ReplaceAll(PersistenceHost host, string library)
        => new()
        {
            Mode = ScanMode.ScanAll,
            LibraryIds = [GetLibraryId(host, library)],
            RefreshOptions = new ScanRefreshOptions
            {
                MetadataRefreshMode = MetadataRefreshMode.FullRefresh,
                ImageRefreshMode = MetadataRefreshMode.FullRefresh,
                ReplaceAllMetadata = true,
                ReplaceAllImages = true
            }
        };

    private static async Task ScanAsync(PersistenceHost host, ScanRequest request)
    {
        var result = await host.Scanner.QueueScan(request).WaitAsync(_timeout, TestContext.Current.CancellationToken);
        Assert.True(host.Errors.Count == 0, string.Join(Environment.NewLine, host.Errors));
        Assert.Equal((ScanStatus.Completed, null), (result.Status, result.Error));
    }

    private static CollectionFolder GetLibrary(PersistenceHost host, string name)
        => host.LibraryManager.GetUserRootFolder().Children.OfType<CollectionFolder>().Single(f => f.Name == name);

    private static Guid GetLibraryId(PersistenceHost host, string name)
        => host.LibraryManager.GetUserRootFolder().Children.OfType<CollectionFolder>().Single(f => f.Name == name).Id;
}
