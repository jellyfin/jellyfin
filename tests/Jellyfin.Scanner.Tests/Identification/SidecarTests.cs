using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Identification.Sidecars;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.FileScan;
using MediaBrowser.Controller.Scanning;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Scanner.Tests.Identification;

public class SidecarTests
{
    public static TheoryData<string, string> Files => new()
    {
        {
            """
            <?xml version="1.0" encoding="utf-8" standalone="yes"?>
            <!-- Kodi -->
            <movie>
              <title> Up </title>
              <originaltitle>Oben</originaltitle>
              <actor><name>Ed Asner</name><tmdbid>1</tmdbid></actor>
              <year>2009</year>
              <premiered>2009-05-28</premiered>
              <id IMDB="tt1049413" TMDB="14160">ignored</id>
              <set tmdbcolid="77"><name>Pixar</name></set>
              <uniqueid type="MyPlugin">x1</uniqueid>
              <uniqueid type="tvdb" />
              <tmdbid></tmdbid>
            </movie>
            """,
            "movie | Up | 2009 | 2009-05-28 | Imdb=tt1049413, MyPlugin=x1, Tmdb=14160, TmdbCollection=77"
        },
        {
            "<movie><title>Up</title><id>tt1049413</id></movie>\nhttps://www.themoviedb.org/movie/14160-up?a=1&b=2",
            "movie | Up | Imdb=tt1049413, Tmdb=14160"
        },
        { "https://www.imdb.com/title/tt1049413/", "(links) | Imdb=tt1049413" },
        { "<musicvideo><title>Hello</title><artist>Adele</artist><artist>B</artist><album>25</album></musicvideo>", "musicvideo | Hello | Album 25 | Adele, B" },
        {
            "<episodedetails><title>Pilot</title><showtitle>Show</showtitle><season>1</season><episode>2</episode><episodenumberend>3</episodenumberend><aired>2008-01-20</aired><tvdbid>349232</tvdbid></episodedetails>",
            "episodedetails | Pilot | 2008 | 2008-01-20 | Show | S1E2-3 | Tvdb=349232"
        },
        {
            """
            <?xml version="1.0"?>
            <episodedetails><title>B</title><season>1</season><episode>3</episode></episodedetails>
            <?xml version="1.0"?>
            <episodedetails><title>A</title><season>1</season><episode>2</episode><uniqueid type="Imdb">tt7</uniqueid></episodedetails>
            """,
            "episodedetails | A / B | S1E2-3 | Imdb=tt7"
        },
        {
            "<episodedetails><title>B</title><episode>3</episode></episodedetails><episodedetails><title>A</title><episode>2</episode></episodedetails>",
            "episodedetails | A / B | SE2-3"
        },
        {
            "<tvshow><title>Show</title><year>2008</year><imdb_id>tt0903747</imdb_id></tvshow> https://www.themoviedb.org/tv/1396 https://thetvdb.com/?tab=series&id=81189",
            "tvshow | Show | 2008 | Imdb=tt0903747, Tmdb=1396, Tvdb=81189"
        },
        { "<season><title>Season 2</title><seasonnumber>2</seasonnumber><tvdbid>5</tvdbid></season>", "season | Season 2 | SE2 | Tvdb=5" },
        {
            "<artist><title>Abba</title><musicbrainzartistid>0a1b2c3d-0000-0000-0000-000000000001</musicbrainzartistid><audiodbartistid>9</audiodbartistid></artist>",
            "artist | Abba | AudioDbArtist=9, MusicBrainzArtist=0a1b2c3d-0000-0000-0000-000000000001"
        },
        {
            "<album><title>Gold</title><year>1992</year><artist>Abba</artist><musicbrainzalbumid>0a1b2c3d-0000-0000-0000-000000000002</musicbrainzalbumid></album>",
            "album | Gold | 1992 | Abba | MusicBrainzAlbum=0a1b2c3d-0000-0000-0000-000000000002"
        },
        {
            "<movie><title>Up</title><tmdbid>none</tmdbid><imdbid>Up</imdbid><tvdbid> 5 </tvdbid></movie>",
            "movie | Up | Tvdb=5"
        },
        {
            "<Item><LocalTitle>Bond</LocalTitle><ProductionYear>1962</ProductionYear><TmdbId>645</TmdbId><IMDB>tt1</IMDB><CollectionItems><CollectionItem><Path>/x</Path></CollectionItem></CollectionItems></Item>",
            "item | Bond | 1962 | Imdb=tt1, Tmdb=645"
        },

        // Broken files give what can be read
        { "<movie><title>Up</title><year>2009</year><plot>A & B</plot><tmdbid>1</tmdbid></movie>", "movie | Up | 2009" },
        { "<movie><title>Up</title><year>19</year><year>old</year></movie>", "movie | Up" },
        { string.Empty, "(nothing)" },
        { "just text", "(nothing)" }
    };

    [Theory]
    [MemberData(nameof(Files))]
    public void Reader_ReadsIdentity(string content, string expected)
    {
        var hints = new SidecarHintReader(_ => content, NullLogger<SidecarHintReader>.Instance).Read("/x.nfo", CreateContext());

        Assert.Equal(expected, Describe(hints));
    }

    [Fact]
    public void Reader_UnreadableFile_GivesNothing()
        => Assert.Null(new SidecarHintReader(_ => throw new IOException(), NullLogger<SidecarHintReader>.Instance).Read("/x.nfo", CreateContext()));

    [Theory]

    // In a library without content type the NFO file decides
    [InlineData(null, "<movie><title>T</title></movie>", "Movie | Movie 0.95")]
    [InlineData(null, "<episodedetails><title>T</title></episodedetails>", "Episode | Episode 0.95, Movie 0.5")]
    [InlineData(null, "<musicvideo><title>T</title></musicvideo>", "MusicVideo | MusicVideo 0.95, Movie 0.5")]
    [InlineData(null, "<tvshow><title>T</title></tvshow>", "Movie | Movie 0.5")]
    [InlineData(null, "https://www.imdb.com/title/tt1049413/", "Movie | Movie 0.5")]

    // Otherwise the content type does, and the NFO file can only add a second candidate
    [InlineData(CollectionType.movies, "<movie><title>T</title></movie>", "Movie | Movie 1")]
    [InlineData(CollectionType.movies, "<episodedetails><title>T</title></episodedetails>", "Movie | Movie 1, Episode 0.5")]
    [InlineData(CollectionType.tvshows, "<movie><title>T</title></movie>", "Episode | Episode 1, Movie 0.5")]
    [InlineData(CollectionType.homevideos, "<movie><title>T</title></movie>", "Video | Video 1")]
    public async Task Type_IsTakenFromNfo(CollectionType? collectionType, string content, string expected)
    {
        using var host = new IdentificationHost(collectionType, "Some/File.mkv", "Some/File.nfo").WithText("Some/File.nfo", content);

        var result = Assert.Single(await host.RunAsync()).Result!;

        Assert.Equal(expected, $"{result.Best.Kind} | {string.Join(", ", result.Candidates.Select(c => FormattableString.Invariant($"{c.Kind} {c.Confidence}")))}");
    }

    [Fact]
    public async Task EpisodeNfo_InMixedLibrary_NamesTheSeries()
    {
        using var host = new IdentificationHost(null, "Show (2005)/tvshow.nfo", "Show (2005)/1.mkv", "Stuff/Odd.mkv", "Stuff/Odd.nfo")
            .WithText("Stuff/Odd.nfo", "<episodedetails><title>Odd</title><showtitle>Show</showtitle><season>2</season><episode>5</episode></episodedetails>");

        Assert.Contains(
            "Episode | Stuff/Odd.mkv | Odd | Series: Show | Season: 2 | Index: 5 | In: Series(Show (2005)), Season(Show (2005)#2) | Confidence: 0.95",
            await host.DescribeAsync());
    }

    [Fact]
    public async Task MovieNfo_OnlyCountsForMovieInOwnFolder()
    {
        using var host = new IdentificationHost(
            CollectionType.movies,
            "Up/Up.mkv",
            "Up/movie.nfo",
            "Up/Up.nfo",
            "Shared/Heat.mkv",
            "Shared/Ronin.mkv",
            "Shared/movie.nfo",
            "Disc/VIDEO_TS/VTS_01_1.VOB",
            "Disc/VIDEO_TS/VIDEO_TS.nfo")
            .WithText("Up/movie.nfo", "<movie><title>From movie.nfo</title></movie>")
            .WithText("Up/Up.nfo", "<movie><title>From Up.nfo</title></movie>")
            .WithText("Shared/movie.nfo", "<movie><title>Wrong</title></movie>")
            .WithText("Disc/VIDEO_TS/VIDEO_TS.nfo", "<movie><title>From disc</title></movie>");

        Assert.Equal(["From disc", "Heat", "Ronin", "From movie.nfo"], (await host.RunAsync()).Select(r => r.Result!.Best.Info.Name));
    }

    [Fact]
    public async Task Nfo_DoesNotTurnPartsAndExtrasIntoItems()
    {
        using var host = new IdentificationHost(
            CollectionType.movies,
            "Up/Up cd1.avi",
            "Up/Up cd2.avi",
            "Up/Up cd2.nfo",
            "Up/Up-trailer.mkv",
            "Up/Up-trailer.nfo")
            .WithText("Up/Up cd2.nfo", "<movie><title>Wrong</title></movie>")
            .WithText("Up/Up-trailer.nfo", "<movie><title>Wrong</title></movie>");

        Assert.Equal(
            [
                "Movie | Up/Up cd1.avi | Up | Parts: Up/Up cd2.avi",
                "Extra | Up/Up-trailer.mkv |  | Extra: Trailer | In: ExtrasOwner(Up/Up cd1.avi)"
            ],
            await host.DescribeAsync());
    }

    private static ScanContext CreateContext()
    {
        var fileSystem = new InMemoryFileSystem();
        fileSystem.AddFile("/x.nfo");
        return ScanContextFactory.Create(fileSystem, "/");
    }

    private static string Describe(SidecarHints? hints)
    {
        if (hints is null)
        {
            return "(nothing)";
        }

        var info = hints.Info;
        string?[] fields =
        [
            hints.RootElement ?? "(links)",
            info.Name,
            info.Year?.ToString(System.Globalization.CultureInfo.InvariantCulture),
            info.PremiereDate?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            info.SeriesName,
            info.IndexNumber is null ? null : FormattableString.Invariant($"S{info.ParentIndexNumber}E{info.IndexNumber}{(info.IndexNumberEnd is { } end ? "-" + end : null)}"),
            info.Album is null ? null : "Album " + info.Album,
            string.Join(", ", info.Artists),
            string.Join(", ", info.ProviderIds.OrderBy(i => i.Key, StringComparer.Ordinal).Select(i => $"{i.Key}={i.Value}"))
        ];
        return string.Join(" | ", fields.Where(f => !string.IsNullOrEmpty(f)));
    }
}
