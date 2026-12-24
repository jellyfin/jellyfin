using System;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Xunit;

namespace Jellyfin.Scanner.Tests.Identification;

public class EpisodeClassifierTests
{
    [Fact]
    public async Task Episodes_InSeasonFolders()
    {
        using var host = new IdentificationHost(
            CollectionType.tvshows,
            "Show (2005)/Season 1/Show S01E01 [tvdbid=7].mkv",
            "Show (2005)/Season 1/Show S01E02/Show S01E02.mkv",
            "Show (2005)/Season 1/03.mkv",
            "Show (2005)/Season 1/Show S01E04 - 1080p.mkv",
            "Show (2005)/Season 1/Show S01E04 - 720p.mkv",
            "Show (2005)/Season 1/Show S01E05 cd1.avi",
            "Show (2005)/Season 1/Show S01E05 cd2.avi",
            "Show (2005)/Season 2/Show S02E01/VIDEO_TS/VTS_01_1.VOB",
            "Show (2005)/Specials/Show S00E01.mkv");

        Assert.Equal(
            [
                "Episode | Show (2005)/Season 1/03.mkv | 03 | Series: Show | Season: 1 | Index: 3 | In: Series(Show (2005)), Season(Show (2005)/Season 1)",
                "Episode | Show (2005)/Season 1/Show S01E01 [tvdbid=7].mkv | Show S01E01 | Series: Show | Season: 1 | Index: 1 | Ids: Tvdb=7 | In: Series(Show (2005)), Season(Show (2005)/Season 1)",
                "Episode | Show (2005)/Season 1/Show S01E02/Show S01E02.mkv | Show S01E02 | Series: Show | Season: 1 | Index: 2 | In: Series(Show (2005)), Season(Show (2005)/Season 1), Folder(Show (2005)/Season 1/Show S01E02)",
                "Episode | Show (2005)/Season 1/Show S01E04 - 1080p.mkv | Show S01E04 - | Series: Show | Season: 1 | Index: 4 | Versions: Show (2005)/Season 1/Show S01E04 - 720p.mkv | In: Series(Show (2005)), Season(Show (2005)/Season 1)",
                "Episode | Show (2005)/Season 1/Show S01E05 cd1.avi | Show S01E05 | Series: Show | Season: 1 | Index: 5 | Parts: Show (2005)/Season 1/Show S01E05 cd2.avi | In: Series(Show (2005)), Season(Show (2005)/Season 1)",
                "Episode | Show (2005)/Season 2/Show S02E01 | Show S02E01 | Series: Show | Season: 2 | Index: 1 | In: Series(Show (2005)), Season(Show (2005)/Season 2)",
                "Episode | Show (2005)/Specials/Show S00E01.mkv | Show S00E01 | Series: Show | Season: 0 | Index: 1 | In: Series(Show (2005)), Season(Show (2005)/Specials)"
            ],
            await host.DescribeAsync());
    }

    [Fact]
    public async Task Episodes_OutsideSeasonFolder_JoinTheExistingOne()
    {
        using var host = new IdentificationHost(
            CollectionType.tvshows,
            "Show/Season 1/Show S01E01.mkv",
            "Show/Show S01E02.mkv",
            "Show/Show S02E01.mkv",
            "Show/Show 2020-01-15.mkv",
            "Show/Show S01E03/video.mkv");

        Assert.Equal(
            [
                "Episode | Show/Season 1/Show S01E01.mkv | Show S01E01 | Series: Show | Season: 1 | Index: 1 | In: Series(Show), Season(Show/Season 1)",
                "Episode | Show/Show 2020-01-15.mkv | Show 2020-01-15 | Year: 2020 | Date: 2020-01-15 | Series: Show | In: Series(Show), Season(Show#)",
                "Episode | Show/Show S01E02.mkv | Show S01E02 | Series: Show | Season: 1 | Index: 2 | In: Series(Show), Season(Show/Season 1)",
                "Episode | Show/Show S01E03/video.mkv | video | Series: Show | Season: 1 | Index: 3 | In: Series(Show), Season(Show/Season 1), Folder(Show/Show S01E03)",
                "Episode | Show/Show S02E01.mkv | Show S02E01 | Series: Show | Season: 2 | Index: 1 | In: Series(Show), Season(Show#2)"
            ],
            await host.DescribeAsync());
    }

    // The name "extras" can also stand for the specials, but in a series, it is the folder of its extras.
    [Theory]
    [InlineData(CollectionType.tvshows, "Show/Show S00E01.mkv", "Show#0", "Show/extras/Bloopers.mkv")]
    [InlineData(CollectionType.tvshows, "Show/Show S00E01.mkv", "Show#0", "Show/Extras/Bloopers.mkv")]
    [InlineData(null, "Show/Show S00E01.mkv", "Show#0", "Show/extras/Bloopers.mkv")]
    [InlineData(CollectionType.tvshows, "Show S00E01.mkv", "Show#0", "Show/extras/Bloopers.mkv")]
    [InlineData(CollectionType.tvshows, "Show/Show S00E01/Show S00E01.mkv", "Show#0", "Show/extras/Bloopers.mkv")]
    [InlineData(CollectionType.tvshows, "Show/Show S00E01.mkv", "Show/Specials", "Show/extras/Bloopers.mkv", "Show/Specials/Show S00E02.mkv")]
    [InlineData(CollectionType.tvshows, "Show/Show S00E01.mkv", "Show/Specials", "Show/Extras/Bloopers.mkv", "Show/Specials/Show S00E02.mkv")]
    [InlineData(CollectionType.tvshows, "Show/Show S00E01.mkv", "Show/Season 0", "Show/extras/Bloopers.mkv", "Show/Season 0/Show S00E02.mkv")]
    [InlineData(CollectionType.tvshows, "Show/Show S00E01.mkv", "Show/Show Extras", "Show/Show Extras/Show S00E02.mkv")]
    public async Task Special_OutsideSeasonFolder_IsNotInTheFolderOfTheExtras(CollectionType? collectionType, string special, string season, params string[] otherFiles)
    {
        using var host = new IdentificationHost(collectionType, ["Show/Season 1/Show S01E01.mkv", special, .. otherFiles]);

        var result = Assert.Single(await host.DescribeAsync(), r => r.StartsWith("Episode | " + special, StringComparison.Ordinal));
        Assert.Contains($"Season({season})", result, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Episodes_WithoutSeriesFolder_AreGroupedByName()
    {
        using var host = new IdentificationHost(
            CollectionType.tvshows,
            "Show (2005)/Season 1/Show S01E01.mkv",
            "Show S01E02.mkv",
            "Other S03E04.mkv",
            "S05E06.mkv");

        Assert.Equal(
            [
                "Episode | Other S03E04.mkv | Other S03E04 | Series: Other | Season: 3 | Index: 4 | In: Series(library#OTHER), Season(library#OTHER#3)",
                "Episode | S05E06.mkv | S05E06 | Season: 5 | Index: 6",
                "Episode | Show (2005)/Season 1/Show S01E01.mkv | Show S01E01 | Series: Show | Season: 1 | Index: 1 | In: Series(Show (2005)), Season(Show (2005)/Season 1)",
                "Episode | Show S01E02.mkv | Show S01E02 | Series: Show | Season: 1 | Index: 2 | In: Series(Show (2005)), Season(Show (2005)/Season 1)"
            ],
            await host.DescribeAsync());
    }

    [Fact]
    public async Task Versions_OutsideSeriesFolder_NeedTheSameSeries()
    {
        using var host = new IdentificationHost(
            CollectionType.tvshows,
            "Lost S01E01 - 1080p.mkv",
            "Lost S01E01 - 720p.mkv",
            "Monk S01E01.mkv",
            "Show/Season 1/S01E01 - 720p.mkv",
            "Show/Season 1/Show S01E01 - 1080p.mkv");

        Assert.Equal(
            [
                ("Lost S01E01 - 1080p.mkv", "Lost S01E01 - 720p.mkv"),
                ("Monk S01E01.mkv", string.Empty),
                ("Show/Season 1/Show S01E01 - 1080p.mkv", "Show/Season 1/S01E01 - 720p.mkv")
            ],
            (await host.RunAsync())
                .Where(r => r.Result!.Candidates.Count > 0)
                .Select(r => (host.GetRelativePath(r.File.Path), string.Join(',', r.Result!.Best.Info.AlternateVersions.Select(host.GetRelativePath)))));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(CollectionType.tvshows)]
    public async Task Versions_NeedTheSameEpisodes(CollectionType? collectionType)
    {
        using var host = new IdentificationHost(
            collectionType,
            "Show/tvshow.nfo",
            "Show/Show S01E01.mkv",
            "Show/Show S01E01-E02.mkv",
            "Show/Show S01E03 - 1080p.mkv",
            "Show/Show S01E03 - 720p.mkv");

        Assert.Equal(
            [
                ("Show/Show S01E01-E02.mkv", "1-2", string.Empty),
                ("Show/Show S01E01.mkv", "1-", string.Empty),
                ("Show/Show S01E03 - 1080p.mkv", "3-", "Show/Show S01E03 - 720p.mkv")
            ],
            await DescribeEpisodesAsync(host));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(CollectionType.tvshows)]
    public async Task Versions_OfSeveralEpisodes_NeedTheSameRange(CollectionType? collectionType)
    {
        using var host = new IdentificationHost(
            collectionType,
            "Show/tvshow.nfo",
            "Show/Show S01E01 - 1080p.mkv",
            "Show/Show S01E01-E02 - 1080p.mkv",
            "Show/Show S01E01-E02 - 720p.mkv",
            "Show/Show S01E01E02 - 480p.mkv",
            "Show/Show S01E01-E03.mkv",
            "Show/Show S01E02-E03.mkv");

        Assert.Equal(
            [
                ("Show/Show S01E01 - 1080p.mkv", "1-", string.Empty),
                ("Show/Show S01E01-E02 - 1080p.mkv", "1-2", "Show/Show S01E01-E02 - 720p.mkv,Show/Show S01E01E02 - 480p.mkv"),
                ("Show/Show S01E01-E03.mkv", "1-3", string.Empty),
                ("Show/Show S01E02-E03.mkv", "2-3", string.Empty)
            ],
            await DescribeEpisodesAsync(host));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(CollectionType.tvshows)]
    public async Task Versions_OfEpisodesNamedByDate_NeedTheSameDay(CollectionType? collectionType)
    {
        using var host = new IdentificationHost(
            collectionType,
            "News/tvshow.nfo",
            "News/News 2023-07-14 - 1080p.mkv",
            "News/News 2023-07-14 - 720p.mkv",
            "News/News 2023-07-15.mkv");

        Assert.Equal(
            [
                ("News/News 2023-07-14 - 1080p.mkv", "-", "News/News 2023-07-14 - 720p.mkv"),
                ("News/News 2023-07-15.mkv", "-", string.Empty)
            ],
            await DescribeEpisodesAsync(host));
    }

    [Fact]
    public async Task SeasonNumber_ComesFromNfoFiles()
    {
        using var host = new IdentificationHost(
            CollectionType.tvshows,
            "Avatar/Book One/season.nfo",
            "Avatar/Book One/01.mkv",
            "One Piece/One Piece - 001.mkv",
            "One Piece/One Piece - 001.nfo")
            .WithText("Avatar/Book One/season.nfo", "<season><seasonnumber>1</seasonnumber></season>")
            .WithText("One Piece/One Piece - 001.nfo", "<episodedetails><title>Romance Dawn</title><season>4</season><episode>2</episode></episodedetails>");

        Assert.Equal(
            [
                "Episode | Avatar/Book One/01.mkv | 01 | Series: Avatar | Season: 1 | Index: 1 | In: Series(Avatar), Season(Avatar/Book One)",
                "Episode | One Piece/One Piece - 001.mkv | Romance Dawn | Series: One Piece | Season: 4 | Index: 2 | In: Series(One Piece), Season(One Piece#4)"
            ],
            await host.DescribeAsync());
    }

    [Fact]
    public async Task MixedLibrary_SeriesNfo_MakesSeries()
    {
        using var host = new IdentificationHost(null, "Odd/tvshow.nfo", "Odd/Pilot.mkv", "Odd/Finale.mkv");

        Assert.Equal(
            [
                "Episode | Odd/Finale.mkv | Finale | Series: Odd | In: Series(Odd), Season(Odd#)",
                "Episode | Odd/Pilot.mkv | Pilot | Series: Odd | In: Series(Odd), Season(Odd#)"
            ],
            await host.DescribeAsync());
    }

    [Fact]
    public async Task MixedLibrary_OnlyNamesSuggestEpisodes_KeepsBothCandidates()
    {
        using var host = new IdentificationHost(
            null,
            "Show/Show - S01E01.mkv",
            "Show/Show - S01E02.mkv",
            "Downloads/Show S01E03.mkv",
            "Downloads/Up (2009).mkv",
            "Pilots/Lost S01E01.mkv",
            "Pilots/Monk S01E01.mkv",
            "Other.S02E01.720p/Other.S02E01.720p.mkv");

        Assert.Equal(
            [
                "Episode | Downloads/Show S01E03.mkv | Show S01E03 | Series: Show | Season: 1 | Index: 3 | In: Folder(Downloads), Series(Show), Season(Show#1) | Confidence: 0.7",
                "Movie | Downloads/Show S01E03.mkv | Show S01E03 | In: Folder(Downloads) | Confidence: 0.5",
                "Movie | Downloads/Up (2009).mkv | Up | Year: 2009 | In: Folder(Downloads)",
                "Episode | Other.S02E01.720p/Other.S02E01.720p.mkv | Other.S02E01 | Series: Other | Season: 2 | Index: 1 | In: Series(library#OTHER), Season(library#OTHER#2) | Confidence: 0.7",
                "Movie | Other.S02E01.720p/Other.S02E01.720p.mkv | Other.S02E01.720p | Confidence: 0.5",
                "Episode | Pilots/Lost S01E01.mkv | Lost S01E01 | Series: Lost | Season: 1 | Index: 1 | In: Folder(Pilots), Series(library#LOST), Season(library#LOST#1) | Confidence: 0.7",
                "Movie | Pilots/Lost S01E01.mkv | Lost S01E01 | In: Folder(Pilots) | Confidence: 0.5",
                "Episode | Pilots/Monk S01E01.mkv | Monk S01E01 | Series: Monk | Season: 1 | Index: 1 | In: Folder(Pilots), Series(library#MONK), Season(library#MONK#1) | Confidence: 0.7",
                "Movie | Pilots/Monk S01E01.mkv | Monk S01E01 | In: Folder(Pilots) | Confidence: 0.5",
                "Episode | Show/Show - S01E01.mkv | Show - S01E01 | Series: Show | Season: 1 | Index: 1 | In: Series(Show), Season(Show#1) | Confidence: 0.7",
                "Movie | Show/Show - S01E01.mkv | Show - S01E01 | In: Folder(Show) | Confidence: 0.5",
                "Episode | Show/Show - S01E02.mkv | Show - S01E02 | Series: Show | Season: 1 | Index: 2 | In: Series(Show), Season(Show#1) | Confidence: 0.7",
                "Movie | Show/Show - S01E02.mkv | Show - S01E02 | In: Folder(Show) | Confidence: 0.5"
            ],
            await host.DescribeAsync());
    }

    // The identified episodes, by path: their episode numbers and their versions.
    private static async Task<(string Path, string Episodes, string Versions)[]> DescribeEpisodesAsync(IdentificationHost host)
        => (await host.RunAsync())
            .Where(r => r.Result is { Candidates.Count: > 0 })
            .Select(r => (Path: host.GetRelativePath(r.File.Path), Info: r.Result!.Best.Info))
            .OrderBy(r => r.Path, System.StringComparer.Ordinal)
            .Select(r => (r.Path, $"{r.Info.IndexNumber}-{r.Info.IndexNumberEnd}", string.Join(',', r.Info.AlternateVersions.Select(host.GetRelativePath))))
            .ToArray();
}
