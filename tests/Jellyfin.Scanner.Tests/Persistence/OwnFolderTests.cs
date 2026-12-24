using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.LocalMetadata.Images;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Scanner.Tests.Persistence;

/// <summary>
/// What the folder of a video, a season or a book says about it.
/// </summary>
[Collection(ServerHostTests.Name)]
public class OwnFolderTests
{
    [Theory]
    [InlineData(CollectionType.movies, "Alien (1979) [tmdbid=348]/Alien.mkv", "")]
    [InlineData(CollectionType.movies, "Alien (1979) [tmdbid=348]/Alien.mkv", "Subtitles/English.srt")]
    [InlineData(CollectionType.movies, "Alien (1979) [tmdbid=348]/Alien.mkv", "Subtitles/English/1.srt | trailers/Teaser.mkv")]
    [InlineData(null, "Alien (1979) [tmdbid=348]/Alien.mkv", "Subtitles/English.srt")]
    public async Task MovieWithASubfolder_KeepsYearPosterAndIds(CollectionType? type, string movie, string others)
    {
        await using var host = await CreateAsync(type, [movie, .. Split(movie, "poster.jpg | " + others)]);

        var item = host.GetItem<Movie>(movie);
        Assert.Equal((1979, "348", 1), (item.ProductionYear, item.GetProviderId(MetadataProvider.Tmdb), CountPosters(host, item)));
        Assert.Contains(host.GetPath("Alien (1979) [tmdbid=348]"), item.GetDeletePaths().Select(p => p.FullName));
    }

    /// <summary>
    /// The folder is deleted with the video, so there must not be anything else in it.
    /// </summary>
    /// <param name="type">The type of the library.</param>
    /// <param name="other">The other file.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData(CollectionType.movies, "Sequel/Aliens.mkv")]
    [InlineData(CollectionType.movies, "More/Sequel/Aliens.mkv")]
    [InlineData(CollectionType.movies, "Sequel/Aliens.dvd.disc")]
    [InlineData(CollectionType.movies, "Sequel/VIDEO_TS/VTS_01_1.VOB")]
    [InlineData(CollectionType.homevideos, "Photos/IMG_1.jpg")]
    [InlineData(CollectionType.homevideos, "IMG_1.jpg")]
    [InlineData(CollectionType.musicvideos, "Sequel/Aliens.mkv")]
    public async Task VideoWithOtherMedia_DoesNotOwnTheFolder(CollectionType? type, string other)
    {
        await using var host = await CreateAsync(type, ["Alien (1979)/Alien.mkv", "Alien (1979)/poster.jpg", "Alien (1979)/" + other]);

        var item = GetVideo(host, "Alien (1979)/Alien.mkv");
        Assert.True(item.IsInMixedFolder);
        Assert.Equal([item.Path], item.GetDeletePaths().Select(p => p.FullName));
    }

    [Theory]
    [InlineData(CollectionType.homevideos)]
    [InlineData(CollectionType.musicvideos)]
    public async Task OnlyVideoInAFolder_KeepsPoster(CollectionType type)
    {
        await using var host = await CreateAsync(type, ["Birthday/video.mp4", "Birthday/poster.jpg", "Birthday/Subtitles/English.srt"]);

        Assert.Equal(1, CountPosters(host, GetVideo(host, "Birthday/video.mp4")));
    }

    [Fact]
    public async Task MovieWithASubfolder_ReadsMovieNfo()
    {
        await using var host = await CreateAsync(CollectionType.movies, ["Alien/Alien.mkv", "Alien/Subtitles/English.srt"], ("Alien/movie.nfo", "<movie><title>From NFO</title><tmdbid>348</tmdbid></movie>"));

        Assert.Equal("348", host.GetItem<Movie>("Alien/Alien.mkv").GetProviderId(MetadataProvider.Tmdb));
    }

    [Theory]
    [InlineData("Season 1 [tvdbid=6]", "Tvdb", "6")]
    [InlineData("Season 1 [tmdbid=7]", "Tmdb", "7")]
    [InlineData("Season 1 [anidbid=8]", "AniDB", "8")]
    [InlineData("Season 1 [imdbid=tt0903747]", "Imdb", null)]
    public async Task Season_HasTheIdsFromItsFolderName(string folder, string provider, string? id)
    {
        await using var host = await CreateAsync(CollectionType.tvshows, [$"Show [tvdbid=5]/{folder}/Show S01E01.mkv"]);

        Assert.Equal("5", host.GetItem<Series>("Show [tvdbid=5]").GetProviderId(MetadataProvider.Tvdb));
        Assert.Equal(id, host.GetItem<Season>("Show [tvdbid=5]/" + folder).GetProviderId(provider));
    }

    [Theory]
    [InlineData("X-Men #1 (1991)/scan.cbz", "X-Men #1 (1991)")]
    [InlineData("Emma (1815)/scan.epub", "Emma")]
    [InlineData("X-Men/X-Men #1 (1991).cbz | X-Men/X-Men #2 (1991).cbz", "X-Men #1 (1991)")]
    public async Task OnlyBookInAFolder_IsNamedAfterIt(string files, string name)
    {
        var books = files.Split(" | ");
        await using var host = await CreateAsync(CollectionType.books, books);

        Assert.Equal(name, host.GetItem<Book>(books[0]).Name);
    }

    [Theory]
    [InlineData("scan.epub")]
    [InlineData("scan.mp3")]
    public async Task BookWithASubfolder_KeepsYearAndCover(string file)
    {
        await using var host = await CreateAsync(CollectionType.books, ["Dune (1965)/" + file, "Dune (1965)/cover.jpg", "Dune (1965)/data/notes.txt"]);

        var item = Assert.Single(host.GetItems(), i => i.Path == host.GetPath("Dune (1965)/" + file));
        Assert.Equal((1965, false, 1), (item.ProductionYear, item.IsInMixedFolder, CountPosters(host, item)));
        Assert.DoesNotContain(host.GetItems(), i => i.Path == host.GetPath("Dune (1965)"));
    }

    // Neither its name nor the cover in it tells which of the books it is about.
    [Theory]
    [InlineData("scan.epub", "Messiah/Messiah.epub")]
    [InlineData("scan.epub", "More/Messiah/Messiah.epub")]
    [InlineData("scan.epub", "Messiah/Messiah.mp3")]
    [InlineData("scan.mp3", "Messiah/Messiah.mp3")]
    [InlineData("scan.mp3", "More/Messiah/Messiah.epub")]
    public async Task BookWithOtherBooks_DoesNotOwnTheFolder(string file, string other)
    {
        await using var host = await CreateAsync(CollectionType.books, ["Dune (1965)/" + file, "Dune (1965)/cover.jpg", "Dune (1965)/" + other]);

        var item = Assert.Single(host.GetItems(), i => i.Path == host.GetPath("Dune (1965)/" + file));
        Assert.Equal((null, true, 0), (item.ProductionYear, item.IsInMixedFolder, CountPosters(host, item)));
        Assert.Single(host.GetItems(), i => i.Path == host.GetPath("Dune (1965)/" + other));
    }

    [Theory]
    [InlineData(CollectionType.movies, "Subtitles/English.srt")]
    [InlineData(CollectionType.movies, "Sequel/Aliens.mkv")]
    [InlineData(null, "Subtitles/English.srt")]
    public async Task MovieWithASubfolder_KeepsItsTrailers(CollectionType? type, string other)
    {
        await using var host = await CreateAsync(type, ["Alien/Alien.mkv", "Alien/trailers/Teaser.mkv", "Alien/" + other]);

        Assert.Equal(GetVideo(host, "Alien/Alien.mkv").Id, Assert.Single(host.GetItems().OfType<Trailer>()).OwnerId);
    }

    private static Video GetVideo(PersistenceHost host, string path) => host.GetItems().OfType<Video>().Single(v => v.Path == host.GetPath(path));

    private static IEnumerable<string> Split(string movie, string others)
        => others.Split(" | ", StringSplitOptions.RemoveEmptyEntries).Select(f => movie[..(movie.IndexOf('/', StringComparison.Ordinal) + 1)] + f);

    private static int CountPosters(PersistenceHost host, BaseItem item)
        => new LocalImageProvider(host.FileSystem).GetImages(item, item.ContainingFolderPath, new DirectoryService(host.FileSystem)).Count(i => i.Type == ImageType.Primary);

    private static async Task<PersistenceHost> CreateAsync(CollectionType? type, IReadOnlyList<string> files, params (string Path, string Content)[] texts)
    {
        var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Library", type, string.Join('\n', files)));
        for (var i = 0; i < files.Count; i++)
        {
            host.AddFile(files[i], 1000 + i);
        }

        foreach (var (path, content) in texts)
        {
            host.AddText(path, content);
        }

        await host.ScanAsync(ScanMode.Incremental);
        Assert.Empty(host.Errors);
        return host;
    }
}
