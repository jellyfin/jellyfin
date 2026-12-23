using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Persistence;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Scanning.Model;
using Xunit;

namespace Jellyfin.Scanner.Tests.Orchestration;

/// <summary>
/// A second library with a folder of the first one: the same folder, or one inside it. Like on the rest of the server, the folder
/// has the type of the first library that has its top folder, whichever of them is scanned. What is only in one of the libraries
/// stays out of the other.
/// </summary>
[Collection(ServerHostTests.Name)]
public class SharedFolderTests
{
    private const string Film = "Sub/Film (2000)/Film (2000).mkv";
    private const string New = "Sub/New (2001)/New (2001).mkv";

    private static readonly string _views = Path.Combine(FixtureLibrary.MemoryRoot, "config", "root", "default");
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(20);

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

        await ScanAsync(host, new ScanRequest { Mode = ScanMode.Full, LibraryIds = [GetLibraryId(host, "Second")] });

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
    [InlineData("A shared folder", true, true, ScanMode.Incremental)]
    [InlineData("A shared folder", true, false, ScanMode.Incremental)]
    [InlineData("Shared folder", true, true, ScanMode.Incremental)]
    [InlineData("Shared folder", false, true, ScanMode.Incremental)]
    [InlineData("A shared folder", true, true, ScanMode.Full)]
    [InlineData("A shared folder", false, true, ScanMode.Full)]
    [InlineData("A shared folder", false, false, ScanMode.Full)]
    [InlineData("Shared folder", false, false, ScanMode.Full)]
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
        host.FileSystem.AddFile(Path.Combine(other, Version), 777);
        host.FileSystem.AddShortcut(Path.Combine(_views, "Second", "Second.mblink"), other);
        host.FileSystem.AddFile(Path.Combine(_views, "Second", "movies.collection"));
        await host.LibraryManager.ValidateTopLibraryFolders(TestContext.Current.CancellationToken);
        host.AddFile(New);
        await ScanAsync(host, new ScanRequest());

        // What VideosController does if a user merges two versions.
        var primary = host.GetItem<Movie>(Film);
        var version = host.GetItems().OfType<Movie>().Single(m => m.Path == Path.Combine(other, Version));
        version.SetPrimaryVersionId(primary.Id);
        primary.LinkedAlternateVersions = [new LinkedChild { ItemId = version.Id, Type = LinkedChildType.LinkedAlternateVersion }];
        host.Save(version, primary);

        host.Remove(Film);
        await ScanAsync(host, new ScanRequest());

        Assert.Null(host.GetItems().OfType<Movie>().Single(m => m.Id.Equals(version.Id)).PrimaryVersionId);
        Assert.Equal([host.GetPath(New)], GetMovies(host, "First"));
        Assert.Equal([version.Path], GetMovies(host, "Second"));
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
        host.FileSystem.AddShortcut(Path.Combine(_views, "Second", "Second.mblink"), Path.Combine(host.GetPath(string.Empty), folder));
        host.FileSystem.AddFile(Path.Combine(_views, "Second", type + ".collection"));
        await host.LibraryManager.ValidateTopLibraryFolders(TestContext.Current.CancellationToken);
        await ScanAsync(host, new ScanRequest { LibraryIds = [GetLibraryId(host, "Second")] });
    }

    private static async Task ScanAsync(PersistenceHost host, ScanRequest request)
    {
        var result = await host.Scanner.QueueScan(request).WaitAsync(_timeout, TestContext.Current.CancellationToken);
        Assert.True(host.Errors.Count == 0, string.Join(Environment.NewLine, host.Errors));
        Assert.Equal((ScanStatus.Completed, null), (result.Status, result.Error));
    }

    private static Guid GetLibraryId(PersistenceHost host, string name)
        => host.LibraryManager.GetUserRootFolder().Children.OfType<CollectionFolder>().Single(f => f.Name == name).Id;
}
