using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Xunit;

namespace Jellyfin.Scanner.Tests.Identification;

public class ExtraClassifierTests
{
    [Fact]
    public async Task Extra_InSharedFolder_BelongsToMovieItIsNamedAfter()
    {
        using var host = new IdentificationHost(
            CollectionType.movies,
            "Pixar/Up (2009).mkv",
            "Pixar/Up (2009)-trailer.mkv",
            "Pixar/Up 2 (2030).mkv",
            "Pixar/Up 2 (2030)-trailer2.mkv",
            "Pixar/Cars-trailer.mkv");

        Assert.Equal(
            [
                "Extra | Pixar/Up (2009)-trailer.mkv |  | Year: 2009 | Extra: Trailer | In: ExtrasOwner(Pixar/Up (2009).mkv)",
                "Extra | Pixar/Up 2 (2030)-trailer2.mkv |  | Year: 2030 | Extra: Trailer | In: ExtrasOwner(Pixar/Up 2 (2030).mkv)"
            ],
            (await host.DescribeAsync()).Where(l => !l.StartsWith("Movie", System.StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Extra_InSharedFolder_PrefersBestMatch()
    {
        using var host = new IdentificationHost(
            CollectionType.movies,
            "Pixar/Up.mkv",
            "Pixar/Up 2.mkv",
            "Pixar/Up 2-trailer.mkv",
            "Pixar/Upside-trailer.mkv",
            "Remakes/Dune (1984) 1080p.mkv",
            "Remakes/Dune (2021) 1080p.mkv",
            "Remakes/Dune (2021)-trailer.mkv");

        Assert.Equal(
            [
                "Extra | Pixar/Up 2-trailer.mkv |  | Extra: Trailer | In: ExtrasOwner(Pixar/Up 2.mkv)",
                "Extra | Remakes/Dune (2021)-trailer.mkv |  | Year: 2021 | Extra: Trailer | In: ExtrasOwner(Remakes/Dune (2021) 1080p.mkv)"
            ],
            (await host.DescribeAsync()).Where(l => !l.StartsWith("Movie", System.StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Extra_InFolderOfMovie_BelongsToIt()
    {
        using var host = new IdentificationHost(
            CollectionType.movies,
            "Up/Up.mkv",
            "Up/theme.mp3",
            "Up/Making Of-featurette.mkv",
            "Up/interviews/Director.mkv",
            "Up/interviews/deeper/Nobody.mkv",
            "Up/interviews/deeper/Nobody-trailer.mkv",
            "Up/interviews/Notes.mp3",
            "Disc/VIDEO_TS/VTS_01_1.VOB",
            "Disc/trailers/Teaser.mkv",
            "Up 2/Up 2 CD1.avi",
            "Up 2/Up 2 CD2.avi",
            "Up 2/trailer.mkv");

        Assert.Equal(
            [
                "Movie | Disc | Disc",
                "Extra | Disc/trailers/Teaser.mkv | Teaser | Extra: Trailer | In: ExtrasOwner(Disc)",
                "Movie | Up 2/Up 2 CD1.avi | Up 2 | Parts: Up 2/Up 2 CD2.avi",
                "Extra | Up 2/trailer.mkv |  | Extra: Trailer | In: ExtrasOwner(Up 2/Up 2 CD1.avi)",
                "Extra | Up/Making Of-featurette.mkv | Making Of | Extra: Featurette | In: ExtrasOwner(Up/Up.mkv)",
                "Movie | Up/Up.mkv | Up",
                "Extra | Up/interviews/Director.mkv | Director | Extra: Interview | In: ExtrasOwner(Up/Up.mkv)",
                "Extra | Up/theme.mp3 |  | Extra: ThemeSong | In: ExtrasOwner(Up/Up.mkv)"
            ],
            await host.DescribeAsync());
    }

    [Fact]
    public async Task Extra_InSeriesOrAlbum_BelongsToContainer()
    {
        using var tv = new IdentificationHost(
            CollectionType.tvshows,
            "Show/theme.mp3",
            "Show/Season 1/Show S01E01.mkv",
            "Show/Season 1/Show S01E01-trailer.mkv",
            "Show/Season 1/extras/Bloopers.mkv");
        using var music = new IdentificationHost(CollectionType.music, "Artist/Album/theme.mp3", "Artist/Album/01.mp3");

        Assert.Equal(
            [
                "Episode | Show/Season 1/Show S01E01.mkv | Show S01E01 | Series: Show | Season: 1 | Index: 1 | In: Series(Show), Season(Show/Season 1)",
                "Extra | Show/Season 1/Show S01E01-trailer.mkv | Show S01E01 | Extra: Trailer | In: ExtrasOwner(Show/Season 1)",
                "Extra | Show/Season 1/extras/Bloopers.mkv | Bloopers | Extra: Unknown | In: ExtrasOwner(Show/Season 1)",
                "Extra | Show/theme.mp3 |  | Extra: ThemeSong | In: ExtrasOwner(Show)"
            ],
            (await tv.DescribeAsync()).Order(System.StringComparer.Ordinal));
        Assert.Contains("Extra | Artist/Album/theme.mp3 |  | Extra: ThemeSong | In: ExtrasOwner(Artist/Album)", await music.DescribeAsync());
    }

    [Fact]
    public async Task ExtrasFolderName_DirectlyInLibrary_IsOrdinaryFolder()
    {
        using var host = new IdentificationHost(CollectionType.movies, "Shorts/Luxo Jr (1986).mkv", "Shorts/Bao (2018).mkv");

        Assert.Equal(
            [
                "Movie | Shorts/Bao (2018).mkv | Bao | Year: 2018 | In: Folder(Shorts)",
                "Movie | Shorts/Luxo Jr (1986).mkv | Luxo Jr | Year: 1986 | In: Folder(Shorts)"
            ],
            await host.DescribeAsync());
    }

    [Fact]
    public async Task ExtraWithoutOwner_IsNoItem()
    {
        using var host = new IdentificationHost(CollectionType.movies, "Cars-trailer.mkv");

        var (_, result) = Assert.Single(await host.RunAsync());

        Assert.NotNull(result);
        Assert.True(result.IsConclusive);
        Assert.Empty(result.Candidates);
    }
}
