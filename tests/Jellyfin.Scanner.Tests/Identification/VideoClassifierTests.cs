using System;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Xunit;

namespace Jellyfin.Scanner.Tests.Identification;

public class VideoClassifierTests
{
    [Fact]
    public async Task Movies_InOwnFolder_AreNamedAfterIt()
    {
        using var host = new IdentificationHost(
            CollectionType.movies,
            "Up (2009) [tmdbid=14160]/Up [tmdbid=1].mkv",
            "Cars (2006)/cars.cd1.avi",
            "Cars (2006)/cars.cd2.avi",
            "Heat (1995)/Heat (1995) - 1080p.mkv",
            "Heat (1995)/Heat (1995) - 2160p.mkv",
            "Heat (1995)/Heat (1995) - 480p.mkv",
            "Tron/Tron (1982) {tvdb-99} tt0084827.mkv");

        Assert.Equal(
            [
                "Movie | Cars (2006)/cars.cd1.avi | Cars (2006) | Parts: Cars (2006)/cars.cd2.avi",
                "Movie | Heat (1995)/Heat (1995) - 2160p.mkv | Heat (1995) | Year: 1995 | Versions: Heat (1995)/Heat (1995) - 1080p.mkv, Heat (1995)/Heat (1995) - 480p.mkv",
                "Movie | Tron/Tron (1982) {tvdb-99} tt0084827.mkv | Tron | Year: 1982 | Ids: Imdb=tt0084827, Tvdb=99",
                "Movie | Up (2009) [tmdbid=14160]/Up [tmdbid=1].mkv | Up (2009) [tmdbid=14160] | Ids: Tmdb=14160"
            ],
            await host.DescribeAsync());
    }

    [Fact]
    public async Task Movies_InSharedFolder_KeepTheirNames()
    {
        using var host = new IdentificationHost(
            CollectionType.movies,
            "Pixar [tmdbid=1]/Up (2009) [tmdbid=14160].mkv",
            "Pixar [tmdbid=1]/Cars (2006).mkv",
            "Action/Heat (1995).mkv",
            "Action/Old/Ronin (1998)/Ronin (1998).mkv");

        Assert.Equal(
            [
                "Movie | Action/Heat (1995).mkv | Heat | Year: 1995 | In: Folder(Action)",
                "Movie | Action/Old/Ronin (1998)/Ronin (1998).mkv | Ronin (1998) | Year: 1998 | In: Folder(Action), Folder(Action/Old)",
                "Movie | Pixar [tmdbid=1]/Cars (2006).mkv | Cars | Year: 2006 | In: Folder(Pixar [tmdbid=1])",
                "Movie | Pixar [tmdbid=1]/Up (2009) [tmdbid=14160].mkv | Up | Year: 2009 | Ids: Tmdb=14160 | In: Folder(Pixar [tmdbid=1])"
            ],
            await host.DescribeAsync());
    }

    [Fact]
    public async Task Discs_AreOneMovie()
    {
        using var host = new IdentificationHost(
            CollectionType.movies,
            "Dune (1984).3d.htab/BDMV/index.bdmv",
            "Dune (1984).3d.htab/Bonus.mkv",
            "Ben Hur (1959)/Ben Hur Disc 1/VIDEO_TS/VTS_01_1.VOB",
            "Ben Hur (1959)/Ben Hur Disc 2/VIDEO_TS/VTS_01_1.VOB",
            "Mixed Up/Mixed Up Disc 1/VIDEO_TS/VTS_01_1.VOB",
            "Mixed Up/Mixed Up Disc 2/BDMV/index.bdmv",
            "Stub/Stub.bluray.disc");

        Assert.Equal(
            [
                "Movie | Ben Hur (1959)/Ben Hur Disc 1 | Ben Hur | Parts: Ben Hur (1959)/Ben Hur Disc 2",
                "Movie | Dune (1984).3d.htab | Dune (1984).3d.htab | Year: 1984 | 3D: HalfTopAndBottom",
                "Movie | Mixed Up/Mixed Up Disc 1 | Mixed Up Disc 1 | In: Folder(Mixed Up)",
                "Movie | Mixed Up/Mixed Up Disc 2 | Mixed Up Disc 2 | In: Folder(Mixed Up)",
                "Movie | Stub/Stub.bluray.disc | Stub | Stub: bluray"
            ],
            await host.DescribeAsync());
    }

    [Fact]
    public async Task Samples_AreNoItems()
    {
        using var host = new IdentificationHost(CollectionType.movies, "Up/Up.mkv", "Up/Up sample.mkv");

        Assert.Equal(["Movie | Up/Up.mkv | Up"], await host.DescribeAsync());
        Assert.All(await host.RunAsync(), r => Assert.NotNull(r.Result));
    }

    /// <summary>
    /// The same file is a sample next to something that it can be one of, and a video of its own otherwise.
    /// </summary>
    /// <param name="type">The type of the library.</param>
    /// <param name="files">The files.</param>
    /// <param name="expected">The files that are found as items.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData(CollectionType.movies, "Free Sample (2012)/Free Sample (2012).mkv", "Free Sample (2012)/Free Sample (2012).mkv")]
    [InlineData(CollectionType.movies, "Free Sample (2012).mkv", "Free Sample (2012).mkv")]
    [InlineData(CollectionType.movies, "Free Sample (2012)/Free Sample (2012).mkv | Free Sample (2012)/Free Sample (2012)-trailer.mkv", "Free Sample (2012)/Free Sample (2012).mkv | Free Sample (2012)/Free Sample (2012)-trailer.mkv")]
    [InlineData(CollectionType.movies, "Up/Up.mkv | Up/Up sample.mkv", "Up/Up.mkv")]
    [InlineData(CollectionType.movies, "Up/Up-trailer.mkv | Up/Up sample.mkv", "Up/Up sample.mkv | Up/Up-trailer.mkv")]
    [InlineData(CollectionType.homevideos, "Trip/Sound Sample.mkv", "Trip/Sound Sample.mkv")]
    [InlineData(CollectionType.musicvideos, "Band/The Sample.mkv", "Band/The Sample.mkv")]
    [InlineData(CollectionType.tvshows, "Show/Season 1/Show S01E02 The Sample.mkv", "Show/Season 1/Show S01E02 The Sample.mkv")]
    [InlineData(CollectionType.tvshows, "Show/Season 1/Show S01E01.mkv | Show/Season 1/Show S01E01 sample.mkv", "Show/Season 1/Show S01E01.mkv")]
    [InlineData(null, "Free Sample (2012)/Free Sample (2012).mkv", "Free Sample (2012)/Free Sample (2012).mkv")]
    [InlineData(null, "Show S01E02 The Sample/Show S01E02 The Sample.mkv", "Show S01E02 The Sample/Show S01E02 The Sample.mkv")]
    [InlineData(null, "Show/Season 1/Show S01E01.mkv | Show/Season 1/Show S01E02 The Sample.mkv", "Show/Season 1/Show S01E01.mkv | Show/Season 1/Show S01E02 The Sample.mkv")]
    [InlineData(null, "Downloads/Show S01E01.mkv | Downloads/Show S01E01 sample 1080p.mkv", "Downloads/Show S01E01.mkv")]
    [InlineData(null, "Show/Show S01E01.mkv | Show/Show S01E01 sample 1080p.mkv", "Show/Show S01E01.mkv")]
    public async Task Sample_IsAnItemIfItIsAlone(CollectionType? type, string files, string expected)
    {
        using var host = new IdentificationHost(type, files.Split(" | "));

        var found = (await host.RunAsync()).Where(r => r.Result is { Candidates.Count: > 0 }).Select(r => host.GetRelativePath(r.File.Path));

        Assert.Equal(expected.Split(" | ").Order(StringComparer.Ordinal), found.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(CollectionType.musicvideos, "MusicVideo | Artist/Artist - Song (2001).mkv | Artist - Song (2001)")]
    [InlineData(CollectionType.homevideos, "Video | Artist/Artist - Song (2001).mkv | Artist - Song (2001) | In: Folder(Artist)")]
    [InlineData(CollectionType.photos, "Video | Artist/Artist - Song (2001).mkv | Artist - Song (2001) | In: Folder(Artist)")]
    [InlineData(CollectionType.movies, "Movie | Artist/Artist - Song (2001).mkv | Artist | Year: 2001")]
    [InlineData(CollectionType.music, null)]
    [InlineData(CollectionType.books, null)]
    public async Task Video_DependsOnContentType(CollectionType collectionType, string? expected)
    {
        using var host = new IdentificationHost(collectionType, "Artist/Artist - Song (2001).mkv");

        Assert.Equal(expected is null ? [] : [expected], await host.DescribeAsync());
    }

    [Theory]
    [InlineData(CollectionType.movies, 1)]
    [InlineData(null, 2)]
    public async Task Versions_NextToSubfolder_AreOnlyGroupedInMovieLibrary(CollectionType? collectionType, int expectedCount)
    {
        using var host = new IdentificationHost(collectionType, "Heat/Heat - 1080p.mkv", "Heat/Heat - 720p.mkv", "Heat/Old/Ronin.mkv");

        Assert.Equal(expectedCount, (await host.DescribeAsync()).Count(l => l.StartsWith("Movie | Heat/Heat", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task MixedLibrary_SeasonWithoutSeries_IsNoMovie()
    {
        using var host = new IdentificationHost(null, "Stuff/season.nfo", "Stuff/A.mkv", "Stuff/B.mkv");

        Assert.Equal(
            ["Video | Stuff/A.mkv | A | In: Folder(Stuff)", "Video | Stuff/B.mkv | B | In: Folder(Stuff)"],
            await host.DescribeAsync());
    }
}
