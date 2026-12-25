using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Providers.MediaInfo;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Persistence;

/// <summary>
/// An album takes its runtime, genres and artists from its songs, so it has to follow them when they change later.
/// </summary>
[Collection(ServerHostTests.Name)]
public class AlbumTests
{
    private readonly Dictionary<string, int> _minutes = new(StringComparer.Ordinal);

    [Theory]
    [InlineData("Band/Album/1.mp3", "Band/Album/2.mp3", ScanMode.ScanChanged)]
    [InlineData("Band/Album/1.mp3", "Band/Album/2.mp3", ScanMode.ScanAll)]
    [InlineData("Band/Album/CD1/1.mp3", "Band/Album/CD2/1.mp3", ScanMode.ScanChanged)]
    [InlineData("Band/Album/CD1/1.mp3", "Band/Album/CD1/2.mp3", ScanMode.ScanChanged)]
    public async Task AddedSong_UpdatesAlbum(string first, string second, ScanMode mode)
    {
        await using var host = await CreateAsync(first);
        Assert.Equal("The Album | 1 | Band | Rock", Describe(host));

        AddSong(host, second, 2, "Guest", "Jazz");
        await host.ScanAsync(mode);

        Assert.Equal("The Album | 3 | Band, Guest | Jazz, Rock", Describe(host));
        Assert.Equal(3 * TimeSpan.TicksPerMinute, host.GetItem<MusicArtist>("Band").RunTimeTicks);
        Assert.Single(await host.ScanAsync(), r => r.Plan.IsEmpty);
    }

    [Theory]
    [InlineData("Band/Album/1.mp3", ScanMode.ScanChanged)]
    [InlineData("Band/Album/1.mp3", ScanMode.ScanAll)]
    [InlineData("Band/Album/CD1/1.mp3", ScanMode.ScanChanged)]
    public async Task ChangedSong_UpdatesAlbum(string song, ScanMode mode)
    {
        await using var host = await CreateAsync(song);

        AddSong(host, song, 5, "Guest", "Jazz");
        await host.ScanAsync(mode);

        Assert.StartsWith("The Album | 5 | ", Describe(host), StringComparison.Ordinal);
        Assert.Contains("Guest", host.GetItem<MusicAlbum>("Band/Album").Artists);
        Assert.Equal(5 * TimeSpan.TicksPerMinute, host.GetItem<MusicArtist>("Band").RunTimeTicks);
    }

    // The scan finds these files as new ones every time, because they have no item. Opening all songs next to them is slow on a network share.
    [Theory]
    [InlineData("Band/Album/cover.txt")]
    [InlineData("Band/Album/Album.cue")]
    [InlineData("Band/Album/Bonus.mkv")]
    [InlineData("Band/Bonus.mkv")]
    public async Task FileWithoutItem_LeavesTheSongsClosed(string file)
    {
        await using var host = await CreateAsync("Band/Album/1.mp3");
        AddSong(host, "Band/Album/2.mp3", 2, "Band", "Rock");
        host.AddFile(file, 777);
        await host.ScanAsync();
        host.OpenedSongs.Clear();

        await host.ScanAsync();

        Assert.Empty(host.OpenedSongs);
    }

    [Fact]
    public async Task NewSong_IsTheOnlyOneThatIsOpened()
    {
        await using var host = await CreateAsync("Band/Album/1.mp3");
        host.OpenedSongs.Clear();

        AddSong(host, "Band/Album/2.mp3", 2, "Band", "Rock");
        await host.ScanAsync();

        Assert.Equal([host.GetPath("Band/Album/2.mp3")], host.OpenedSongs);
    }

    /// <summary>
    /// What an NFO file says about the album comes before what the songs say, also when only a song has changed.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task ChangedSong_LeavesMetadataOfAlbum()
    {
        await using var host = await CreateAsync("Band/Album/1.mp3", i => (i.Name, i.Genres) = ("From NFO", ["Classical"]));
        Assert.Equal("From NFO | 1 | Band | Classical", Describe(host));

        AddSong(host, "Band/Album/1.mp3", 5, "Band", "Jazz");
        await host.ScanAsync();

        Assert.Equal("From NFO | 5 | Band | Classical", Describe(host));
    }

    [Fact]
    public async Task Lookup_HasIdsOfArtistFolder()
    {
        const string Id = "0383dadf-2a4e-4d10-a46a-e9e041da8eb3";
        await using var host = await CreateAsync("Band/Album/1.mp3");
        var artist = Assert.Single(host.GetItems().OfType<MusicArtist>());
        artist.SetProviderId(MetadataProvider.MusicBrainzArtist, Id);
        await host.LibraryManager.UpdateItemAsync(artist, artist.GetParent(), ItemUpdateType.MetadataEdit, TestContext.Current.CancellationToken);
        Assert.Equal(Id, Assert.Single(host.GetItems().OfType<MusicArtist>()).GetProviderId(MetadataProvider.MusicBrainzArtist));

        var lookup = host.GetItem<MusicAlbum>("Band/Album").GetLookupInfo();

        Assert.Equal(Id, lookup.ArtistProviderIds[nameof(MetadataProvider.MusicBrainzArtist)]);
    }

    [Fact]
    public async Task ChangedSong_LeavesOtherAlbumsAlone()
    {
        await using var host = await CreateAsync("Band/Album/1.mp3");
        AddSong(host, "Band/Second/1.mp3", 7, "Band", "Rock");
        await host.ScanAsync();

        AddSong(host, "Band/Album/1.mp3", 5, "Band", "Rock");
        await host.ScanAsync();

        Assert.Equal(["Updated Band", "Updated Band/Album", "Updated Band/Album/1.mp3"], host.Events.Order(StringComparer.Ordinal));
        Assert.Equal(12 * TimeSpan.TicksPerMinute, host.GetItem<MusicArtist>("Band").RunTimeTicks);
    }

    private static string Describe(PersistenceHost host)
    {
        var album = host.GetItem<MusicAlbum>("Band/Album");
        return $"{album.Name} | {album.RunTimeTicks / TimeSpan.TicksPerMinute} | {string.Join(", ", album.Artists.Order())} | {string.Join(", ", album.Genres.Order())}";
    }

    private async Task<PersistenceHost> CreateAsync(string song, Action<BaseItem>? album = null)
    {
        var library = new FixtureLibrary("Music", CollectionType.music, song);
        if (album is not null)
        {
            library.SetMetadata("Band/Album", album);
        }

        var host = await PersistenceHost.CreateAsync(library, AddProbe);
        AddSong(host, song, 1, "Band", "Rock");
        await host.ScanAsync();
        return host;
    }

    private void AddSong(PersistenceHost host, string path, int minutes, string artist, string genre)
    {
        host.Library.SetMetadata(path, i =>
        {
            var song = (Audio)i;
            (song.Name, song.Album, song.Artists, song.AlbumArtists, song.Genres) = ("Song", "The Album", [artist], ["Band"], [genre]);
        });
        host.FileSystem.AddFile(host.GetPath(path), 1000 * minutes, InMemoryFileSystem.Timestamp.AddDays(minutes));
        _minutes[host.GetPath(path)] = minutes;
    }

    private void AddProbe(IServiceCollection services)
    {
        var encoder = new Mock<IMediaEncoder>();
        encoder.Setup(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync((MediaInfoRequest request, CancellationToken _) => new MediaInfo
        {
            Container = "mp3",
            RunTimeTicks = _minutes[request.MediaSource.Path] * TimeSpan.TicksPerMinute,
            MediaStreams = [new() { Type = MediaStreamType.Audio, Codec = "mp3" }]
        });
        services.AddSingleton(encoder.Object);
        services.AddSingleton<IMetadataProvider, ProbeProvider>();
    }
}
