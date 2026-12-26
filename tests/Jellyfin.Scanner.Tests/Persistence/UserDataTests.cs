using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Enrichment;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Scanner.Tests.Persistence;

/// <summary>
/// What a user did with an item, such as where they stopped, goes to the item that takes its place. It does not change what they
/// did with another copy.
/// </summary>
[Collection(ServerHostTests.Name)]
public class UserDataTests
{
    private const string Film = "Alien (1979)/Alien (1979).mkv";
    private const string OtherCopy = "Copies/Alien (1979)/Alien (1979).mkv";

    private static readonly string _otherLibrary = Path.Combine(FixtureLibrary.MemoryRoot, "media", "Kids");
    private static readonly string _movedFilm = Path.Combine(_otherLibrary, "Alien (1979)", "Alien (1979).mkv");

    private readonly User _user = new("user", "provider", "provider");

    // The new file is stored first, because it could be the old one that was moved. The old item is deleted at the end.
    [Theory]
    [InlineData(CollectionType.tvshows, "Show/Season 1/Show S01E01.avi", "Show/Season 1/Show S01E01 WEB.mkv")]
    [InlineData(CollectionType.tvshows, "Show/Season 1/Show S01E01.avi", "Show/Season 01/Show S01E01 WEB.mkv")]
    [InlineData(CollectionType.tvshows, "Show/Season 1/Show S01E01.avi", "Show (2005)/Season 1/Show S01E01 WEB.mkv")]
    [InlineData(CollectionType.tvshows, "Show/Show S01E01.avi", "Show/Season 1/Show S01E01 WEB.mkv")]
    [InlineData(CollectionType.music, "Artist/Album/01 - Song.mp3", "Artist/Album/01 - Song.flac")]
    [InlineData(CollectionType.music, "Artist/Album/01 - Song.mp3", "Artist/Album FLAC/01 - Song.flac")]
    [InlineData(CollectionType.movies, "Alien (1979)/Alien (1979).avi", "Alien (1979)/Alien (1979) WEB.mkv")]
    public async Task ReplacedFile_HandsOnItsUserData(CollectionType type, string oldFile, string newFile)
    {
        await using var host = await CreateAsync(type, oldFile);
        await SetAsync(host, oldFile, 45, 0);

        await ReplaceAsync(host, oldFile, newFile);

        Assert.Equal((45, false), Get(host, newFile));
    }

    // Both were stored for a while, for example because the library was scanned before the old file was removed.
    [Theory]
    [InlineData(CollectionType.music, "Artist/Album/01 - Song.mp3", "Artist/Album/01 - Song.flac")]
    [InlineData(CollectionType.movies, "Alien (1979).mkv", "Alien Remastered (1979).mkv")]
    public async Task RemovedFile_HandsItsUserDataToTheOtherInTheFolder(CollectionType type, string removed, string kept)
    {
        await using var host = await CreateAsync(type, removed, kept);
        await SetAsync(host, removed, 45, 0);
        await SetAsync(host, kept, 15, 1);

        host.Remove(removed);
        await host.ScanAsync();

        Assert.Equal((45, false), Get(host, kept));
    }

    // The libraries are written one after the other. The new one can come before or after the one that the movie was in.
    [Theory]
    [InlineData("A Kids")]
    [InlineData("Z Kids")]
    public async Task FileInAnotherLibrary_GetsTheUserData(string library)
    {
        await using var host = await CreateAsync(CollectionType.movies, Film, "Brazil (1985)/Brazil (1985).mkv");
        await SetAsync(host, Film, 45, 0);

        host.Remove(Path.GetDirectoryName(Film)!);
        host.AddFile(_movedFilm);
        var view = Path.Combine(FixtureLibrary.MemoryRoot, "config", "root", "default", library);
        host.FileSystem.AddShortcut(Path.Combine(view, "Kids.mblink"), _otherLibrary);
        host.FileSystem.AddFile(Path.Combine(view, "movies.collection"));
        await host.LibraryManager.ValidateTopLibraryFolders(TestContext.Current.CancellationToken);
        await RunAsync(host);

        Assert.Equal((45, false), Get(host, _movedFilm));
    }

    [Fact]
    public async Task FileReplacedTwice_HandsOnWhatTheUserDidLast()
    {
        const string First = "Show/Season 1/Show S01E01.avi";
        const string Second = "Show/Season 1/Show S01E01 WEB.mkv";
        const string Third = "Show/Season 1/Show S01E01 BluRay.mkv";
        await using var host = await CreateAsync(CollectionType.tvshows, First);
        await SetAsync(host, First, 45, 0);

        await ReplaceAsync(host, First, Second);
        await SetAsync(host, Second, 0, null);
        await ReplaceAsync(host, Second, Third);

        Assert.Equal((0, false), Get(host, Third));
    }

    // It was watched up to another point, marked as unplayed, made a favourite, or never touched. The user watched the removed one later.
    [Theory]
    [InlineData(15, false, false)]
    [InlineData(0, false, false)]
    [InlineData(0, false, true)]
    [InlineData(0, true, false)]
    [InlineData(null, false, false)]
    public async Task CopyInAnotherFolder_KeepsItsOwnUserData(int? minutes, bool isFavorite, bool isRefreshed)
    {
        await using var host = await CreateAsync(CollectionType.movies, Film, OtherCopy);
        await SetAsync(host, Film, 45, 0);
        if (minutes is not null)
        {
            await SetAsync(host, OtherCopy, minutes.Value, minutes == 0 ? null : 1, isFavorite);
        }

        var before = Get(host, OtherCopy);
        host.Remove(Path.GetDirectoryName(Film)!);
        await host.ScanAsync();

        var id = host.GetItem<Movie>(OtherCopy).Id;
        var request = new ScanRequest();
        if (isRefreshed)
        {
            var options = new ScanRefreshOptions { MetadataRefreshMode = MetadataRefreshMode.FullRefresh, ReplaceAllMetadata = true };
            request = new ScanRequest { Mode = ScanMode.EnrichMetadata, ItemIds = [id], RefreshOptions = options };
        }
        else
        {
            host.FileSystem.AddFile(host.GetPath(OtherCopy), 2048, DateTime.UtcNow);
        }

        var result = await host.ScanAsync(request);

        Assert.Equal([id], result[0].Updated);
        Assert.Equal(before, Get(host, OtherCopy));
    }

    // If the versions have the same ID at a provider, the newest data wins, as it does when the server shows a movie with several
    // versions. Otherwise the version keeps what it has.
    [Theory]
    [InlineData(true, 0, 1, 45)]
    [InlineData(true, 1, 0, 15)]
    [InlineData(false, 0, 1, 15)]
    [InlineData(false, 0, null, 45)]
    public async Task RemovedPrimary_LeavesTheNewestUserData(bool haveSameId, int removedDaysAgo, int? keptDaysAgo, int expected)
    {
        var name = haveSameId ? "Alien (1979)" : "Brazil (1985)";
        var (removed, kept) = ($"{name}/{name} - A.mkv", $"{name}/{name} - B.mkv");
        await using var host = await CreateAsync(CollectionType.movies, removed, kept);
        Assert.Equal(host.GetItem<Movie>(removed).Id, host.GetItem<Movie>(kept).PrimaryVersionId);
        await SetAsync(host, removed, 45, removedDaysAgo);
        if (keptDaysAgo is not null)
        {
            await SetAsync(host, kept, 15, keptDaysAgo);
        }

        host.Remove(removed);
        await host.ScanAsync();

        Assert.Equal((expected, false), Get(host, kept));
    }

    // Without its ID, the movie cannot be recognised when it comes back. The first refresh that works finds it out.
    [Fact]
    public async Task ItemWhoseProviderIsDown_GetsTheUserDataLater()
    {
        const string Unknown = "Unknown/Unknown.mkv";
        const string Again = "Again/Again.mkv";
        var isDown = false;
        var provider = new FakeRemoteProvider<Movie, MovieInfo>("Online", _ => isDown ? throw new HttpRequestException("It is down.") : CreateResult());
        await using var host = await PersistenceHost.CreateAsync(
            new FixtureLibrary("Movies", CollectionType.movies, Unknown + "\nKeep.txt"),
            s => s.AddSingleton<IMetadataProvider>(provider));
        await AddUserAsync(host);
        await RunAsync(host);
        await SetAsync(host, Unknown, 45, 0);
        host.Remove("Unknown");
        await RunAsync(host);

        isDown = true;
        host.AddFile(Again, 2048);
        await RunAsync(host);
        Assert.Null(Get(host, Again));
        isDown = false;
        await RunAsync(host);

        Assert.Equal((45, false), Get(host, Again));

        static MetadataResult<Movie> CreateResult()
        {
            var movie = new Movie { Name = "Alien" };
            movie.SetProviderId(MetadataProvider.Tmdb, "348");
            return new MetadataResult<Movie> { Item = movie, HasMetadata = true };
        }
    }

    private static async Task ReplaceAsync(PersistenceHost host, string oldFile, string newFile)
    {
        host.Remove(oldFile);
        host.AddFile(newFile, 2048);
        await host.ScanAsync();
    }

    // For more than one library, or with errors that are expected.
    private static async Task RunAsync(PersistenceHost host)
    {
        var result = await host.Scanner.RunAsync(new ScanRequest(), null, TestContext.Current.CancellationToken);
        Assert.Equal((ScanStatus.Completed, null), (result.Status, result.Error));
    }

    // The item that the rest of the server uses.
    private static BaseItem GetItem(PersistenceHost host, string file)
        => host.LibraryManager.GetItemById(Assert.Single(host.GetItems(), i => i.Path == host.GetPath(file)).Id)!;

    private static void SetMetadata(BaseItem item)
    {
        switch (item)
        {
            case Series:
                item.SetProviderId(MetadataProvider.Tvdb, "1");
                break;
            case Movie when item.Name is null:
                item.SetProviderId(MetadataProvider.Tmdb, "348");
                break;
            case Audio song:
                (song.Name, song.Album, song.AlbumArtists, song.IndexNumber) = ("Song", "Album", ["Artist"], 1);
                break;
        }
    }

    private async Task<PersistenceHost> CreateAsync(CollectionType type, params string[] files)
    {
        var library = new FixtureLibrary("Library", type, string.Join('\n', files));
        string[] others = ["Show", "Show (2005)", _movedFilm, "Alien (1979)/Alien (1979) WEB.mkv", "Artist/Album/01 - Song.flac", "Artist/Album FLAC/01 - Song.flac"];
        foreach (var file in files.Concat(others).Where(f => !f.StartsWith("Brazil", StringComparison.Ordinal)))
        {
            library.SetMetadata(file, SetMetadata);
        }

        var host = await PersistenceHost.CreateAsync(library);
        for (var i = 0; i < files.Length; i++)
        {
            host.AddFile(files[i], 1000 + i);
        }

        await AddUserAsync(host);
        await host.ScanAsync();
        return host;
    }

    private async Task AddUserAsync(PersistenceHost host)
    {
        await using var context = host.CreateDbContext();
        context.Users.Add(_user);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    // What the server does: it stores the same under all keys, and keeps it with the item in memory. What is marked as unplayed has no date.
    private async Task SetAsync(PersistenceHost host, string file, int minutes, int? daysAgo, bool isFavorite = false)
    {
        var item = GetItem(host, file);
        await using var context = host.CreateDbContext();
        context.UserData.RemoveRange(context.UserData.Where(u => u.ItemId.Equals(item.Id)));
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var rows = item.GetUserDataKeys().Select(key => new UserData
        {
            ItemId = item.Id,
            Item = null,
            UserId = _user.Id,
            User = null,
            CustomDataKey = key,
            PlaybackPositionTicks = TimeSpan.FromMinutes(minutes).Ticks,
            PlayCount = daysAgo is null ? 0 : 1,
            LastPlayedDate = daysAgo is null ? null : new DateTime(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc).AddDays(-daysAgo.Value),
            IsFavorite = isFavorite
        }).ToArray();
        context.UserData.AddRange(rows);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        item.UserData = rows;
    }

    private (int Minutes, bool IsFavorite)? Get(PersistenceHost host, string file)
    {
        var item = GetItem(host, file);
        using var context = host.CreateDbContext();
        var stored = Find(context.UserData.Where(u => u.ItemId.Equals(item.Id)).ToList());
        Assert.Equal(stored, Find(item.UserData));
        return stored;

        // The server uses the first key that there is something for.
        (int Minutes, bool IsFavorite)? Find(ICollection<UserData> data)
        {
            var rows = data.Where(u => u.UserId.Equals(_user.Id)).ToDictionary(u => u.CustomDataKey);
            return item.GetUserDataKeys().Where(rows.ContainsKey).Select(k => rows[k]).FirstOrDefault() is { } row
                ? ((int)TimeSpan.FromTicks(row.PlaybackPositionTicks).TotalMinutes, row.IsFavorite)
                : null;
        }
    }
}
