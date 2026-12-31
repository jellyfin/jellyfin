using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Xunit;

namespace Jellyfin.Scanner.Tests.Identification;

public class PhotoAndFolderClassifierTests
{
    [Fact]
    public async Task Photos_MakeTheirFolderAnAlbum()
    {
        using var host = new IdentificationHost(
            CollectionType.photos,
            "Trip/Beach.jpg",
            "Trip/cover.jpg",
            "Trip/Videos/Clip 1.mp4",
            "Trip/Videos/Clip 1.jpg",
            "Trip/Videos/folder.jpg",
            "Trip/Mixed/Clip 1.mp4",
            "Trip/Mixed/Clip 10.jpg");

        Assert.Equal(
            [
                "Photo | Trip/Beach.jpg | Beach | In: PhotoAlbum(Trip)",
                "Video | Trip/Mixed/Clip 1.mp4 | Clip 1 | In: PhotoAlbum(Trip), PhotoAlbum(Trip/Mixed)",
                "Photo | Trip/Mixed/Clip 10.jpg | Clip 10 | In: PhotoAlbum(Trip), PhotoAlbum(Trip/Mixed)",
                "Video | Trip/Videos/Clip 1.mp4 | Clip 1 | In: PhotoAlbum(Trip), Folder(Trip/Videos)"
            ],
            await host.DescribeAsync());
    }

    [Fact]
    public async Task Photos_DisabledInLibrary_AreLeftOut()
    {
        using var host = new IdentificationHost(CollectionType.homevideos, "Trip/Beach.jpg", "Trip/Clip.mp4");
        host.Context.LibraryOptions.EnablePhotos = false;

        Assert.Equal(["Video | Trip/Clip.mp4 | Clip | In: Folder(Trip)"], await host.DescribeAsync());
    }

    [Theory]
    [InlineData("Bond [BoxSet]")]
    [InlineData("Bond")]
    public async Task BoxSets_AreMarkedByNameOrFile(string folder)
    {
        using var host = new IdentificationHost(
            CollectionType.movies,
            folder + "/Dr No (1962)/Dr No (1962).mkv",
            folder + "/collection.xml",
            "Other/Up (2009)/Up (2009).mkv");

        Assert.Equal(
            [
                $"Movie | {folder}/Dr No (1962)/Dr No (1962).mkv | Dr No (1962) | Year: 1962 | In: BoxSet({folder})",
                "Movie | Other/Up (2009)/Up (2009).mkv | Up (2009) | Year: 2009 | In: Folder(Other)"
            ],
            await host.DescribeAsync());
    }

    [Fact]
    public async Task BoxSetFile_DoesNotCountForSubfolders()
    {
        using var host = new IdentificationHost(CollectionType.movies, "Bond/collection.xml", "Bond/Connery/Dr No.mkv", "Bond/Connery/Goldfinger.mkv");

        Assert.Equal(
            [
                "Movie | Bond/Connery/Dr No.mkv | Dr No | In: BoxSet(Bond), Folder(Bond/Connery)",
                "Movie | Bond/Connery/Goldfinger.mkv | Goldfinger | In: BoxSet(Bond), Folder(Bond/Connery)"
            ],
            await host.DescribeAsync());
    }

    [Fact]
    public async Task Playlists_AreItems()
    {
        using var host = new IdentificationHost(
            CollectionType.music,
            "Abba/Gold/01.mp3",
            "Abba/Best.m3u",
            "Party [playlist]/playlist.xml",
            "Sleep/playlist.xml",
            "Not Only/playlist.xml",
            "Not Only/01.mp3");

        Assert.Equal(
            [
                "Playlist | Abba/Best.m3u | Best | In: MusicArtist(Abba)",
                "Audio | Abba/Gold/01.mp3 | 01 | In: MusicArtist(Abba), MusicAlbum(Abba/Gold)",
                "Audio | Not Only/01.mp3 | 01 | In: MusicAlbum(Not Only)",
                "Playlist | Party [playlist] | Party",
                "Playlist | Sleep | Sleep"
            ],
            await host.DescribeAsync());
    }

    [Fact]
    public async Task PlaylistFiles_OnlyCountInMusicAndMixedLibraries()
    {
        using var movies = new IdentificationHost(CollectionType.movies, "Best.m3u");
        using var mixed = new IdentificationHost(null, "Best.m3u");

        Assert.Empty(await movies.DescribeAsync());
        Assert.Equal(["Playlist | Best.m3u | Best"], await mixed.DescribeAsync());
    }

    [Fact]
    public async Task UnreadableNeighbour_DoesNotKeepOthersFromBeingIdentified()
    {
        using var host = new IdentificationHost(CollectionType.music, "Abba/Gold/01.mp3", "Abba/Broken/01.mp3");
        host.FileSystem.MakeUnreadable(host.GetFullPath("Abba/Broken"));

        Assert.Equal(["Audio | Abba/Gold/01.mp3 | 01 | In: MusicArtist(Abba), MusicAlbum(Abba/Gold)"], await host.DescribeAsync());
    }

    [Fact]
    public async Task IgnoredFiles_DoNotInfluenceTheirNeighbours()
    {
        using var host = new IdentificationHost(CollectionType.movies, "Up/Up.mkv", "Up/@eaDir/Junk.mkv", "Up/.hidden.mkv");

        Assert.Equal("Movie | Up/Up.mkv | Up", (await host.DescribeAsync()).Single());
    }
}
