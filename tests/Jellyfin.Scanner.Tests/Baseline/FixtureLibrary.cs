using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Scanner.Tests.Baseline;

/// <summary>
/// A library that only exists in memory, and the items a scan of it has to produce.
/// </summary>
internal sealed class FixtureLibrary
{
    private readonly Dictionary<string, Action<BaseItem>> _metadata;

    public FixtureLibrary(string name, CollectionType? collectionType, string files, string expectedItems = "", Dictionary<string, Action<BaseItem>>? metadata = null)
    {
        Name = name;
        CollectionType = collectionType;
        Files = SplitLines(files);
        ExpectedItems = SplitLines(expectedItems);
        RootPath = Path.Combine(MemoryRoot, "media", name);
        _metadata = (metadata ?? []).ToDictionary(m => GetFullPath(m.Key), m => m.Value, StringComparer.Ordinal);
    }

    /// <summary>
    /// Gets the folder that all in-memory paths are below. It does not exist on disk.
    /// </summary>
    public static string MemoryRoot { get; } = Path.GetFullPath(Path.DirectorySeparatorChar + "jellyfin-in-memory");

    public static IReadOnlyList<FixtureLibrary> All { get; } =
    [
        new(
            "Movies",
            Data.Enums.CollectionType.movies,
            files: """
                .hidden/Hidden Movie (2000)/Hidden Movie (2000).mkv
                @eaDir/Synology Junk.mkv
                Avatar (2009)/Avatar (2009).3d.hsbs.mkv
                Blade Runner (1982)/Blade Runner (1982) - Final Cut.mkv
                Blade Runner (1982)/Blade Runner (1982) - Theatrical.mkv
                Dune (2021)/BDMV/STREAM/00000.m2ts
                Dune (2021)/BDMV/index.bdmv
                Inception (2010)/Inception (2010)-sample.mkv
                Inception (2010)/Inception (2010)-trailer.mkv
                Inception (2010)/Inception (2010).mkv
                Inception (2010)/Inception (2010).trickplay/320 - 10x10/0.jpg
                Inception (2010)/extras/Behind the Scenes.mkv
                Inception (2010)/featurettes/Dream Levels.mkv
                Inception (2010)/movie.nfo
                Inception (2010)/poster.jpg
                Inception (2010)/sample/sample.mkv
                Inception (2010)/trailers/Teaser.mkv
                Kill Bill Vol. 1 (2003)/Kill Bill Vol. 1 (2003)-cd1.avi
                Kill Bill Vol. 1 (2003)/Kill Bill Vol. 1 (2003)-cd2.avi
                Loose Movie (2015).mp4
                Partial Download (2022)/Partial Download (2022).mkv.part
                Remote Movie (2020)/Remote Movie (2020).strm
                Star Wars [boxset]/Star Wars (1977)/Star Wars (1977).mkv
                Star Wars [boxset]/The Empire Strikes Back (1980)/The Empire Strikes Back (1980).mkv
                Stub Movie (2005)/Stub Movie (2005).dvd.disc
                The Matrix (1999)/VIDEO_TS/VIDEO_TS.IFO
                The Matrix (1999)/VIDEO_TS/VTS_01_1.VOB
                """,
            expectedItems: """
                BoxSet | Path: Star Wars [boxset] | Name: Star Wars
                Movie | Path: Avatar (2009)/Avatar (2009).3d.hsbs.mkv | Name: Avatar (2009) | Year: 2009 | 3D: HalfSideBySide
                Movie | Path: Blade Runner (1982)/Blade Runner (1982) - Final Cut.mkv | Name: Blade Runner (1982) | Year: 1982 | Versions: Blade Runner (1982)/Blade Runner (1982) - Theatrical.mkv
                Movie | Path: Dune (2021) | Name: Dune (2021) | Year: 2021 | VideoType: BluRay
                Movie | Path: Inception (2010)/Inception (2010).mkv | Name: Inception | Year: 2010 | Ids: Imdb=tt1375666, Tmdb=27205 | Genres: Science Fiction | Studios: Fixture Studios
                Movie | Path: Kill Bill Vol. 1 (2003)/Kill Bill Vol. 1 (2003)-cd1.avi | Name: Kill Bill Vol. 1 (2003) | Year: 2003 | Parts: Kill Bill Vol. 1 (2003)/Kill Bill Vol. 1 (2003)-cd2.avi
                Movie | Path: Loose Movie (2015).mp4 | Name: Loose Movie | Year: 2015
                Movie | Path: Remote Movie (2020)/Remote Movie (2020).strm | Name: Remote Movie (2020) | Year: 2020
                Movie | Path: Star Wars [boxset]/Star Wars (1977)/Star Wars (1977).mkv | Name: Star Wars (1977) | Parent: Star Wars [boxset] | Year: 1977
                Movie | Path: Star Wars [boxset]/The Empire Strikes Back (1980)/The Empire Strikes Back (1980).mkv | Name: The Empire Strikes Back (1980) | Parent: Star Wars [boxset] | Year: 1980
                Movie | Path: Stub Movie (2005)/Stub Movie (2005).dvd.disc | Name: Stub Movie (2005) | Year: 2005 | VideoType: Dvd
                Movie | Path: The Matrix (1999) | Name: The Matrix (1999) | Year: 1999 | VideoType: Dvd
                Trailer | Path: Inception (2010)/Inception (2010)-trailer.mkv | Name: Trailer | Owner: Inception (2010)/Inception (2010).mkv | Extra: Trailer | Year: 2010 | Genres: Science Fiction | Studios: Fixture Studios
                Trailer | Path: Inception (2010)/trailers/Teaser.mkv | Name: Teaser | Owner: Inception (2010)/Inception (2010).mkv | Extra: Trailer | Year: 2010 | Genres: Science Fiction | Studios: Fixture Studios
                Video | Path: Inception (2010)/Inception (2010)-sample.mkv | Name: Sample | Owner: Inception (2010)/Inception (2010).mkv | Extra: Sample | Year: 2010 | Genres: Science Fiction | Studios: Fixture Studios
                Video | Path: Inception (2010)/extras/Behind the Scenes.mkv | Name: Behind the Scenes | Owner: Inception (2010)/Inception (2010).mkv | Extra: Unknown | Year: 2010 | Genres: Science Fiction | Studios: Fixture Studios
                Video | Path: Inception (2010)/featurettes/Dream Levels.mkv | Name: Dream Levels | Owner: Inception (2010)/Inception (2010).mkv | Extra: Featurette | Year: 2010 | Genres: Science Fiction | Studios: Fixture Studios
                """,
            metadata: new()
            {
                ["Inception (2010)/Inception (2010).mkv"] = item =>
                {
                    item.Name = "Inception";
                    item.ProductionYear = 2010;
                    item.SetProviderId(MetadataProvider.Imdb, "tt1375666");
                    item.SetProviderId(MetadataProvider.Tmdb, "27205");
                    item.AddGenre("Science Fiction");
                    item.AddStudio("Fixture Studios");
                }
            }),
        new(
            "Tv",
            Data.Enums.CollectionType.tvshows,
            files: """
                .trash/Deleted Show/Deleted Show S01E01.mkv
                Breaking Bad (2008)/Season 01/Breaking Bad S01E01.mkv
                Breaking Bad (2008)/Season 01/Breaking Bad S01E01.nfo
                Breaking Bad (2008)/Season 01/Breaking Bad S01E02-E03.mkv
                Breaking Bad (2008)/Season 01/season.nfo
                Breaking Bad (2008)/Season 02/Breaking Bad S02E01.mkv
                Breaking Bad (2008)/Specials/Breaking Bad S00E01.mkv
                Breaking Bad (2008)/extras/Cast Interview.mkv
                Breaking Bad (2008)/tvshow.nfo
                Daily Show/Daily Show 2020-01-15.mkv
                Firefly/Firefly S01E01.mkv
                Firefly/Firefly S01E02.mkv
                Firefly/Firefly S01E03 sample.mkv
                One Piece/One Piece - 001.mkv
                One Piece/One Piece - 002.mkv
                """,
            expectedItems: """
                Episode | Path: Breaking Bad (2008)/Season 01/Breaking Bad S01E01.mkv | Name: Pilot | Parent: Breaking Bad (2008)/Season 01 | Season: 1 | Index: 1 | Ids: Tvdb=349232
                Episode | Path: Breaking Bad (2008)/Season 01/Breaking Bad S01E02-E03.mkv | Name: Breaking Bad S01E02-E03 | Parent: Breaking Bad (2008)/Season 01 | Season: 1 | Index: 2 | IndexEnd: 3
                Episode | Path: Breaking Bad (2008)/Season 02/Breaking Bad S02E01.mkv | Name: Breaking Bad S02E01 | Parent: Breaking Bad (2008)/Season 02 | Season: 2 | Index: 1
                Episode | Path: Breaking Bad (2008)/Specials/Breaking Bad S00E01.mkv | Name: Breaking Bad S00E01 | Parent: Breaking Bad (2008)/Specials | Season: 0 | Index: 1
                Episode | Path: Daily Show/Daily Show 2020-01-15.mkv | Name: Daily Show 2020-01-15 | Parent: Daily Show | Year: 2020
                Episode | Path: Firefly/Firefly S01E01.mkv | Name: Firefly S01E01 | Parent: Firefly | Season: 1 | Index: 1
                Episode | Path: Firefly/Firefly S01E02.mkv | Name: Firefly S01E02 | Parent: Firefly | Season: 1 | Index: 2
                Episode | Path: One Piece/One Piece - 001.mkv | Name: One Piece | Parent: One Piece | Index: 1
                Episode | Path: One Piece/One Piece - 002.mkv | Name: One Piece | Parent: One Piece | Index: 2
                Season | Name: Season 1 | Parent: Firefly | Index: 1
                Season | Name: Season Unknown | Parent: Daily Show
                Season | Name: Season Unknown | Parent: One Piece
                Season | Path: Breaking Bad (2008)/Season 01 | Name: Season 1 | Parent: Breaking Bad (2008) | Index: 1
                Season | Path: Breaking Bad (2008)/Season 02 | Name: Season 2 | Parent: Breaking Bad (2008) | Index: 2
                Season | Path: Breaking Bad (2008)/Specials | Name: Specials | Parent: Breaking Bad (2008) | Index: 0
                Series | Path: Breaking Bad (2008) | Name: Breaking Bad | Year: 2008 | Ids: Tmdb=1396, Tvdb=81189 | Genres: Drama | Studios: AMC
                Series | Path: Daily Show | Name: Daily Show
                Series | Path: Firefly | Name: Firefly
                Series | Path: One Piece | Name: One Piece
                Video | Path: Breaking Bad (2008)/extras/Cast Interview.mkv | Name: Cast Interview | Owner: Breaking Bad (2008) | Extra: Unknown | Year: 2008 | Genres: Drama | Studios: AMC
                """,
            metadata: new()
            {
                ["Breaking Bad (2008)"] = item =>
                {
                    item.Name = "Breaking Bad";
                    item.ProductionYear = 2008;
                    item.SetProviderId(MetadataProvider.Tmdb, "1396");
                    item.SetProviderId(MetadataProvider.Tvdb, "81189");
                    item.AddGenre("Drama");
                    item.AddStudio("AMC");
                },
                ["Breaking Bad (2008)/Season 01/Breaking Bad S01E01.mkv"] = item =>
                {
                    item.Name = "Pilot";
                    item.IndexNumber = 1;
                    item.ParentIndexNumber = 1;
                    item.SetProviderId(MetadataProvider.Tvdb, "349232");
                }
            }),
        new(
            "Music",
            Data.Enums.CollectionType.music,
            files: """
                Artist A/Album One (2001)/01 - Track One.mp3
                Artist A/Album One (2001)/02 - Track Two.mp3
                Artist A/Album One (2001)/album.nfo
                Artist A/Album One (2001)/folder.jpg
                Artist A/artist.nfo
                Artist B/Double Album/CD1/01 - Opening.flac
                Artist B/Double Album/CD1/02 - Middle.flac
                Artist B/Double Album/CD2/01 - Closing.flac
                Loose Track.mp3
                Various Artists/Compilation Hits/01 - Hit One.mp3
                Various Artists/Compilation Hits/02 - Hit Two.mp3
                """,
            expectedItems: """
                Audio | Path: Artist A/Album One (2001)/01 - Track One.mp3 | Name: 01 - Track One | Parent: Artist A/Album One (2001)
                Audio | Path: Artist A/Album One (2001)/02 - Track Two.mp3 | Name: 02 - Track Two | Parent: Artist A/Album One (2001)
                Audio | Path: Artist B/Double Album/CD1/01 - Opening.flac | Name: 01 - Opening | Parent: Artist B/Double Album/CD1
                Audio | Path: Artist B/Double Album/CD1/02 - Middle.flac | Name: 02 - Middle | Parent: Artist B/Double Album/CD1
                Audio | Path: Artist B/Double Album/CD2/01 - Closing.flac | Name: 01 - Closing | Parent: Artist B/Double Album/CD2
                Audio | Path: Loose Track.mp3 | Name: Loose Track
                Audio | Path: Various Artists/Compilation Hits/01 - Hit One.mp3 | Name: 01 - Hit One | Parent: Various Artists/Compilation Hits
                Audio | Path: Various Artists/Compilation Hits/02 - Hit Two.mp3 | Name: 02 - Hit Two | Parent: Various Artists/Compilation Hits
                Folder | Path: Artist B/Double Album/CD1 | Name: CD1 | Parent: Artist B/Double Album
                Folder | Path: Artist B/Double Album/CD2 | Name: CD2 | Parent: Artist B/Double Album
                MusicAlbum | Path: Artist A/Album One (2001) | Name: Album One (2001) | Parent: Artist A | Year: 2001 | Ids: MusicBrainzAlbum=22222222-2222-2222-2222-222222222222 | Genres: Rock
                MusicAlbum | Path: Artist B/Double Album | Name: Double Album | Parent: Artist B
                MusicAlbum | Path: Various Artists/Compilation Hits | Name: Compilation Hits | Parent: Various Artists
                MusicArtist | Path: Artist A | Name: Artist A | Ids: MusicBrainzArtist=11111111-1111-1111-1111-111111111111 | Genres: Rock
                MusicArtist | Path: Artist B | Name: Artist B
                MusicArtist | Path: Various Artists | Name: Various Artists
                """,
            metadata: new()
            {
                ["Artist A"] = item =>
                {
                    item.Name = "Artist A";
                    item.SetProviderId(MetadataProvider.MusicBrainzArtist, "11111111-1111-1111-1111-111111111111");
                    item.AddGenre("Rock");
                },
                ["Artist A/Album One (2001)"] = item =>
                {
                    item.Name = "Album One (2001)";
                    item.ProductionYear = 2001;
                    item.SetProviderId(MetadataProvider.MusicBrainzAlbum, "22222222-2222-2222-2222-222222222222");
                    item.AddGenre("Rock");
                }
            }),
        new(
            "Books",
            Data.Enums.CollectionType.books,
            files: """
                Audiobooks/Dune Audiobook/Dune Audiobook - Chapter 01.mp3
                Audiobooks/Dune Audiobook/Dune Audiobook - Chapter 02.mp3
                Audiobooks/Single File Book/Single File Book.m4b
                Comics/Fixture Comic 001.cbz
                Frank Herbert/Dune/Dune.pdf
                J. R. R. Tolkien/The Hobbit/The Hobbit.epub
                """,
            expectedItems: """
                AudioBook | Path: Audiobooks/Dune Audiobook/Dune Audiobook - Chapter 01.mp3 | Name: Dune Audiobook - Chapter 01 | Parent: Audiobooks/Dune Audiobook | Index: 1
                AudioBook | Path: Audiobooks/Dune Audiobook/Dune Audiobook - Chapter 02.mp3 | Name: Dune Audiobook - Chapter 02 | Parent: Audiobooks/Dune Audiobook | Index: 2
                AudioBook | Path: Audiobooks/Single File Book/Single File Book.m4b | Name: Single File Book | Parent: Audiobooks
                Book | Path: Comics/Fixture Comic 001.cbz | Name: Comics
                Book | Path: Frank Herbert/Dune/Dune.pdf | Name: Dune | Parent: Frank Herbert
                Book | Path: J. R. R. Tolkien/The Hobbit/The Hobbit.epub | Name: The Hobbit | Parent: J. R. R. Tolkien
                Folder | Path: Audiobooks | Name: Audiobooks
                Folder | Path: Audiobooks/Dune Audiobook | Name: Dune Audiobook | Parent: Audiobooks
                Folder | Path: Frank Herbert | Name: Frank Herbert
                Folder | Path: J. R. R. Tolkien | Name: J. R. R. Tolkien
                """),
        new(
            "Photos",
            Data.Enums.CollectionType.homevideos,
            files: """
                .thumbnails/IMG_0001.jpg
                Loose Photo.jpg
                Vacation 2020/Day 2/Clip 01.mp4
                Vacation 2020/Day 2/IMG_0003.jpg
                Vacation 2020/IMG_0001.jpg
                Vacation 2020/IMG_0002.png
                """,
            expectedItems: """
                Photo | Path: Loose Photo.jpg | Name: Loose Photo
                Photo | Path: Vacation 2020/Day 2/IMG_0003.jpg | Name: IMG_0003 | Parent: Vacation 2020/Day 2
                Photo | Path: Vacation 2020/IMG_0001.jpg | Name: IMG_0001 | Parent: Vacation 2020
                Photo | Path: Vacation 2020/IMG_0002.png | Name: IMG_0002 | Parent: Vacation 2020
                PhotoAlbum | Path: Vacation 2020 | Name: Vacation 2020
                PhotoAlbum | Path: Vacation 2020/Day 2 | Name: Day 2 | Parent: Vacation 2020
                Video | Path: Vacation 2020/Day 2/Clip 01.mp4 | Name: Clip 01 | Parent: Vacation 2020/Day 2
                """),
        new(
            "Mixed",
            collectionType: null,
            files: """
                Home Video.mp4
                Notes.txt
                Photo.jpg
                Some Movie (2015)/Some Movie (2015).mkv
                Some Show/Season 1/Some Show S01E01.mkv
                Some Show/Season 1/Some Show S01E02.mkv
                Songs/Song.mp3
                """,
            expectedItems: """
                Audio | Path: Songs/Song.mp3 | Name: Song | Parent: Songs
                Episode | Path: Some Show/Season 1/Some Show S01E01.mkv | Name: Some Show S01E01 | Parent: Some Show/Season 1 | Season: 1 | Index: 1
                Episode | Path: Some Show/Season 1/Some Show S01E02.mkv | Name: Some Show S01E02 | Parent: Some Show/Season 1 | Season: 1 | Index: 2
                Folder | Path: Songs | Name: Songs
                Movie | Path: Home Video.mp4 | Name: Home Video
                Movie | Path: Some Movie (2015)/Some Movie (2015).mkv | Name: Some Movie (2015) | Year: 2015
                Season | Path: Some Show/Season 1 | Name: Season 1 | Parent: Some Show | Index: 1
                Series | Path: Some Show | Name: Some Show
                """)
    ];

    public string Name { get; }

    public CollectionType? CollectionType { get; }

    public string RootPath { get; }

    public IReadOnlyList<string> Files { get; }

    /// <summary>
    /// Gets the expected items, in the format of <see cref="LibrarySnapshot"/>.
    /// </summary>
    public IReadOnlyList<string> ExpectedItems { get; }

    /// <summary>
    /// Gets the people that an NFO file would name, by relative path.
    /// </summary>
    public Dictionary<string, PersonInfo[]> People { get; } = new(StringComparer.Ordinal);

    public string GetFullPath(string relativePath)
        => Path.Combine(RootPath, relativePath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>
    /// Finds what an NFO file would say about the item at the given path.
    /// </summary>
    /// <param name="path">The full item path.</param>
    /// <returns>An action that sets the metadata, or <c>null</c> if there is none.</returns>
    public Action<BaseItem>? FindMetadata(string path) => _metadata.GetValueOrDefault(path);

    /// <summary>
    /// Changes what an NFO file would say.
    /// </summary>
    /// <param name="relativePath">The path of the item.</param>
    /// <param name="apply">An action that sets the metadata.</param>
    public void SetMetadata(string relativePath, Action<BaseItem> apply) => _metadata[GetFullPath(relativePath)] = apply;

    private static string[] SplitLines(string text)
        => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
