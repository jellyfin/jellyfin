namespace Jellyfin.Scanner.Tests.Enrichment;

/// <summary>
/// What <see cref="MetadataSourceTests"/> expects: whether the item changed, how often online providers were asked, where the value
/// of each property is from, as <see cref="SampleMetadata.DescribeSources"/> returns it, and the people.
/// </summary>
internal static class MetadataSources
{
    /// <summary>
    /// Recorded when the scanner before this one still gave the same results. One line per type and scenario.
    /// </summary>
    public const string All = """
        Audio | File changed | changed, 2 lookups | 1DE-1821BD2-B82-1---0D2-11218887B1F78D2788 | Shared Actor (Role 1), Actor 1
        Audio | Full refresh | changed, 2 lookups | 8DE-8881BD8-B88-8---0D8-88818887B8F78D8788 | Shared Actor (Role 1), Actor 1
        Audio | Local metadata changed | changed, 0 lookups | 1DE-1881BD8-B88-1---0D8-11818887B1918D8788 | Shared Actor (Role 1), Actor 1
        Audio | Locked fields | changed, 2 lookups | 1DE-1821BD2-B82-1---0D8-112-8887B1F78D2788 | Stored
        Audio | Locked | changed, 0 lookups | 8DE-888-0D8-B88-8---8D8-888-888-B88-8D8-88 | Stored
        Audio | New | changed, 2 lookups | 1DE-1-21BD27-22-1---1-2-112111-7B177-D27-2 | Shared Actor (Role 1), Actor 1
        Audio | New, locked by its local metadata | changed, 0 lookups | 1D--1--1BD-7-2--1---1-0-11-111-7B111-D-7-2 | Shared Actor (Role 1), Actor 1
        Audio | New, not found anywhere | changed, 2 lookups | --------0----2--------0------------------2 |
        Audio | New, online only | changed, 2 lookups | 2DE-2-220D27-22-2-----2-24222--7B466-D27-2 | Shared Actor (Role 2), Actor 2
        Audio | Nothing changed | same, 0 lookups | 8DE-888-0D8-B88-8---8D8-888-888-B88-8D8-88 | Stored
        Audio | Replace everything | changed, 2 lookups | 1DE-1821BD2-B82-1---0D2-11218887B1F78D2788 | Shared Actor (Role 1), Actor 1
        Audio | Replace everything, not found anywhere | changed, 2 lookups | 8DE-888-0D8-B88-8---8D8-888-888-B88-8D8-88 | Stored
        AudioBook | File changed | changed, 2 lookups | 1DE-1821BD2-B82-1---0D2-11218887B1F788E1B88 | Shared Actor (Role 1), Actor 1
        AudioBook | Full refresh | changed, 2 lookups | 8DE-8881BD8-B88-8---0D8-88818887B8F788E1B88 | Shared Actor (Role 1), Actor 1
        AudioBook | Local metadata changed | changed, 0 lookups | 1DE-1881BD8-B88-1---0D8-11818887B19188E1B88 | Shared Actor (Role 1), Actor 1
        AudioBook | Locked fields | changed, 2 lookups | 1DE-1821BD2-B82-1---0D8-112-8887B1F788E1B88 | Stored
        AudioBook | Locked | changed, 0 lookups | 8DE-888-0D8-B88-8---8D8-888-888-B88-88E-B88 | Stored
        AudioBook | New | changed, 2 lookups | 1DE-1-21BD27-22-1---1-2-112111-7B177--E1B-1 | Shared Actor (Role 1), Actor 1
        AudioBook | New, locked by its local metadata | changed, 0 lookups | 1D--1--1BD-7-2--1---1-0-11-111-7B111---1B-1 | Shared Actor (Role 1), Actor 1
        AudioBook | New, not found anywhere | changed, 2 lookups | --------0----2--------0-------------------1 |
        AudioBook | New, online only | changed, 2 lookups | 2DE-2-220D27-22-2-----2-24222--7B466--E2B-1 | Shared Actor (Role 2), Actor 2
        AudioBook | Nothing changed | same, 0 lookups | 8DE-888-0D8-B88-8---8D8-888-888-B88-88E-B88 | Stored
        AudioBook | Replace everything | changed, 2 lookups | 1DE-1821BD2-B82-1---0D2-11218887B1F788E1B88 | Shared Actor (Role 1), Actor 1
        AudioBook | Replace everything, not found anywhere | changed, 2 lookups | 8DE-888-0D8-B88-8---8D8-888-888-B88-88E-B88 | Stored
        Book | File changed | changed, 2 lookups | 8D2-11071D81-18-808-11218887B1F781E1B88 | Shared Actor (Role 1), Actor 1
        Book | Full refresh | changed, 2 lookups | 8D8-88078D81-88-808-88818887B8F788E1B88 | Shared Actor (Role 1), Actor 1
        Book | Local metadata changed | changed, 0 lookups | 8D8-11071D81-18-808-11818887B19181E1B88 | Shared Actor (Role 1), Actor 1
        Book | Locked fields | changed, 2 lookups | 8D2-11071D81-18-808-112-8887B1F781E1B88 | Stored
        Book | Locked | changed, 0 lookups | 8D8-880-8D8--88-888-888-888-B88-88E-B88 | Stored
        Book | New | changed, 2 lookups | --2-11071D11-1---12-112111-7B177-1E1B-1 | Shared Actor (Role 1), Actor 1
        Book | New, locked by its local metadata | changed, 0 lookups | ----11071D11-1---10-11-111-7B111-1-1B-1 | Shared Actor (Role 1), Actor 1
        Book | New, not found anywhere | changed, 2 lookups | ------0---1-------0-------------------1 |
        Book | New, online only | changed, 2 lookups | --2-24072D12-4----2-24222--7B466-4E2B-1 | Shared Actor (Role 2), Actor 2
        Book | Nothing changed | same, 0 lookups | 8D8-880-8D8--88-888-888-888-B88-88E-B88 | Stored
        Book | Replace everything | changed, 2 lookups | 8D2-11071D81-18-808-11218887B1F781E1B88 | Shared Actor (Role 1), Actor 1
        Book | Replace everything, not found anywhere | changed, 2 lookups | 8D8-880-8D8--88-888-888-888-B88-88E-B88 | Stored
        BoxSet | File changed | changed, 2 lookups | 8D2-11E8B1E81-2--8-1182111818DE1FD271D88 | Shared Actor (Role 1), Actor 1
        BoxSet | Full refresh | changed, 2 lookups | 8D8-88E8B8E88-8--8-1888188818DE1FD878D88 | Shared Actor (Role 1), Actor 1
        BoxSet | Local metadata changed | changed, 0 lookups | 8D8-11E8B1E81-8--8-1188111818DE199871D88 | Shared Actor (Role 1), Actor 1
        BoxSet | Locked fields | changed, 2 lookups | 8D2-11E8B1E81-2--8-0882118818DE1F5271D88 | Stored
        BoxSet | Locked | changed, 0 lookups | 8D8-88E8B8E88-8--8--888-888-8DE-888-8D88 | Stored
        BoxSet | New | changed, 2 lookups | --2-1118B1E81-2----11-2111211DE175271D-8 | Shared Actor (Role 1), Actor 1
        BoxSet | New, locked by its local metadata | changed, 0 lookups | ----1118B1-81------11--111-11D-111-71D-8 | Shared Actor (Role 1), Actor 1
        BoxSet | New, not found anywhere | changed, 2 lookups | ------18---8--------0------------------8 |
        BoxSet | New, online only | changed, 2 lookups | --2-2418B4E82-2-----2-22242--DE264272D-8 | Shared Actor (Role 2), Actor 2
        BoxSet | Nothing changed | same, 0 lookups | 8D8-88E8B8E88-8--8--888-888-8DE-888-8D88 | Stored
        BoxSet | Replace everything | changed, 2 lookups | 8D2-11E8B1E81-2--8-1182111818DE1F5271D88 | Shared Actor (Role 1), Actor 1
        BoxSet | Replace everything, not found anywhere | changed, 2 lookups | 8D8-88E8B8-88-8--8--888-888-8DE-888-8D88 | Stored
        Episode | File changed | changed, 2 lookups | 112-8DE181278D27B82-118-8-0181211181BD2FB887B1E-8D8 | Stored
        Episode | Full refresh | changed, 2 lookups | 888-8DE188878D87B88-888-8-0088818181BD8FB887B8E-8D8 | Stored
        Episode | Local metadata changed | changed, 0 lookups | 118-8DE181878D87B88-118-8-0181811181BD899887B1E-8D8 | Stored
        Episode | Locked fields | changed, 2 lookups | 112-8DE181278D2-B82-118-8-0081218181BD2F3887B1E-8D8 | Stored
        Episode | Locked | changed, 0 lookups | 888-8DE-88808D8-B88-888-8-80888-888-BD88888-B8E-8D8 | Stored
        Episode | New | changed, 2 lookups | 112----1-127-D27422-11-----1-12111-1BD273--7-1E--D1 | Shared Actor (Role 1), Actor 1
        Episode | New, locked by its local metadata | changed, 0 lookups | 11-----1-1-7-D-742--11-----1-1-111-1BD-11--7-1---D1 | Shared Actor (Role 1), Actor 1
        Episode | New, not found anywhere | changed, 2 lookups | -----------0----42---------0----------------------1 |
        Episode | New, online only | changed, 2 lookups | 242----2-420-D27422-24-----2-42224--BD262--7-4E--D1 | Shared Actor (Role 2), Actor 2
        Episode | Nothing changed | same, 0 lookups | 888-8DE-88808D8-B88-888-8-80888-888-BD88888-B8E-8D8 | Stored
        Episode | Replace everything | changed, 2 lookups | 112-8DE181278D27B82-118-8-0181211181BD2F3887B1E-8D8 | Stored
        Episode | Replace everything, not found anywhere | changed, 2 lookups | 888-8DE-88808D8-B88-888-8-80888-888-BD88888-B8E-8D8 | Stored
        Folder | File changed | changed, 2 lookups | 8D2-11E71D81-18-8-0181218881BD2FB1E1B88 |
        Folder | Full refresh | changed, 2 lookups | 8D8-88E78D81-88-8-0088818881BD8FB8E1B88 |
        Folder | Local metadata changed | changed, 0 lookups | 8D8-11E71D81-18-8-0181818881BD8991E1B88 |
        Folder | Locked fields | changed, 2 lookups | 8D2-11E71D81-18-8-0081218881BD2F31E1B88 |
        Folder | Locked | changed, 0 lookups | 8D8-88E-8D8--88-8-80888-888-BD8888E-B88 |
        Folder | New | changed, 2 lookups | --2-11171D11-1-----1-12111-1BD2731E1B-1 |
        Folder | New, locked by its local metadata | changed, 0 lookups | ----11171D11-1-----1-1-111-1BD-111-1B-1 |
        Folder | New, not found anywhere | changed, 2 lookups | ------1---1--------0------------------1 |
        Folder | New, online only | changed, 2 lookups | --2-24172D12-4-----2-42224--BD2624E2B-1 |
        Folder | Nothing changed | same, 0 lookups | 8D8-88E-8D8--88-8-80888-888-BD8888E-B88 |
        Folder | Replace everything | changed, 2 lookups | 8D2-11E71D81-18-8-0181218881BD2F31E1B88 |
        Folder | Replace everything, not found anywhere | changed, 2 lookups | 8D8-88E-8D8--88-8-80888-888-BD8888E-B88 |
        Genre | File changed | changed, 2 lookups | 8D2-11071D81-18-808-11218887B1F71D2788 |
        Genre | Full refresh | changed, 2 lookups | 8D8-88078D81-88-808-88818887B8F78D8788 |
        Genre | Local metadata changed | changed, 2 lookups | 8D2-11071D81-18-808-11218887B1F71D2788 |
        Genre | Locked fields | changed, 2 lookups | 8D2-11071D81-18-808-112-8887B1F71D2788 |
        Genre | Locked | changed, 0 lookups | 8D8-880-8D8--88-888-888-888-B88-8D8-88 |
        Genre | New | changed, 2 lookups | --2-11071D11-1---12-112111-7B1771D27-2 |
        Genre | New, locked by its local metadata | changed, 0 lookups | ----11071D11-1---10-11-111-7B1111D-7-2 |
        Genre | New, not found anywhere | changed, 2 lookups | ------0---1-------0------------------2 |
        Genre | New, online only | changed, 2 lookups | --2-24072D12-4----2-24222--7B4662D27-2 |
        Genre | Nothing changed | changed, 2 lookups | 8D2-11071D81-18-808-11218887B1F71D2788 |
        Genre | Replace everything | changed, 2 lookups | 8D2-11071D81-18-808-11218887B1F71D2788 |
        Genre | Replace everything, not found anywhere | changed, 2 lookups | 8D8-880-8D8--88-888-888-888-B88-8D8-88 |
        Movie | File changed | changed, 2 lookups | 88E-11811D871DE81-2--8-1182111818DE1FD87B1E-18E8 | Shared Actor (Role 1), Actor 1
        Movie | Full refresh | changed, 2 lookups | 88E-88818D878DE88-8--8-1888188818DE0FD87B8E-88E8 | Shared Actor (Role 1), Actor 1
        Movie | Local metadata changed | changed, 0 lookups | 88E-11811D871DE81-8--8-1188111818DE19987B1E-18E8 | Shared Actor (Role 1), Actor 1
        Movie | Locked fields | changed, 2 lookups | 88E-11811D871DE81-2--8-0882118818DE1F587B1E-18E8 | Stored
        Movie | Locked | changed, 0 lookups | 88E-888-808-8DE88-8--8--888-888-8DE0888-B8E-88E8 | Stored
        Movie | New | changed, 2 lookups | ----11-11D-71D181-2----11-2111211DE175-7-1E-1-E8 | Shared Actor (Role 1), Actor 1
        Movie | New, locked by its local metadata | changed, 0 lookups | ----11-11D-71D181------11--111-11D-111-7-1--1--8 | Shared Actor (Role 1), Actor 1
        Movie | New, not found anywhere | changed, 2 lookups | ---------0----18--------0----------0-----------8 |
        Movie | New, online only | changed, 2 lookups | ----24-220-72D182-2-----2-22242--DE264-7-4E-2-E8 | Shared Actor (Role 2), Actor 2
        Movie | Nothing changed | same, 0 lookups | 88E-888-808-8DE88-8--8--888-888-8DE-888-B8E-88E8 | Stored
        Movie | Replace everything | changed, 2 lookups | 88E-11811D871DE81-2--8-1182111818DE1F587B1E-18E8 | Shared Actor (Role 1), Actor 1
        Movie | Replace everything, not found anywhere | changed, 2 lookups | 88E-888-808-8DE88-8--8--888-888-8DE0888-B8E-88E8 | Stored
        MusicAlbum | File changed | changed, 2 lookups | 8DE-1821BD2-81-1--8-0181112188E71FE1B1E-8 | AlbumArtists 102, AlbumArtists, AlbumArtists 302, Artists 203, Artists, Artists 303
        MusicAlbum | Full refresh | changed, 2 lookups | 8DE-8881BD8-88-1--8-0881888188E78FE0B8E-8 | AlbumArtists 102, AlbumArtists, AlbumArtists 302, Artists 203, Artists, Artists 303
        MusicAlbum | Local metadata changed | changed, 2 lookups | 8DE-1821BD2-81-1--8-0181112188E71FE1B1E-8 | AlbumArtists 102, AlbumArtists, AlbumArtists 302, Artists 203, Artists, Artists 303
        MusicAlbum | Locked fields | changed, 2 lookups | 8DE-1821BD2-81-1--8-0881118188E71F61B1E-8 | AlbumArtists 102, AlbumArtists, AlbumArtists 302, Artists 203, Artists, Artists 303
        MusicAlbum | Locked | changed, 0 lookups | 8DE-888-BD8-88----8-888-888-88E-8880B8E-8 | AlbumArtists 402, AlbumArtists, Artists 403, Artists
        MusicAlbum | New | changed, 2 lookups | -DE-1-21BD2741-1----11-1112111E71761B1E-4 | AlbumArtists 102, AlbumArtists, AlbumArtists 302, Artists 203, Artists, Artists 303
        MusicAlbum | New, locked by its local metadata | changed, 0 lookups | -D--1--1BD-741-1----11-111-111-711-1B1--4 | AlbumArtists 102, AlbumArtists
        MusicAlbum | New, not found anywhere | changed, 2 lookups | --------4---4--------0-------------0----4 |
        MusicAlbum | New, online only | changed, 2 lookups | -DE-2-224D2744-2-----4-22422--E72662B4E-4 | AlbumArtists 302, AlbumArtists, Artists 203, Artists, Artists 303
        MusicAlbum | Nothing changed | changed, 2 lookups | 8DE-1821BD2-81-1--8-0181112188E71FE1B1E-8 | AlbumArtists 102, AlbumArtists, AlbumArtists 302, Artists 203, Artists, Artists 303
        MusicAlbum | Replace everything | changed, 2 lookups | 8DE-1821BD2-81-1--8-0181112188E71F61B1E-8 | AlbumArtists 102, AlbumArtists, AlbumArtists 302, Artists 203, Artists, Artists 303
        MusicAlbum | Replace everything, not found anywhere | changed, 2 lookups | 8---888-BD8-88----8-888-888-88E-8880-8E-8 | Stored
        MusicArtist | File changed | changed, 2 lookups | 8D2-11071D81-18-8-0181218881BD2FB1E1B88 |
        MusicArtist | Full refresh | changed, 2 lookups | 8D8-88078D81-88-8-0088818881BD8FB0E1B88 |
        MusicArtist | Local metadata changed | changed, 2 lookups | 8D2-11071D81-18-8-0181218881BD2FB1E1B88 |
        MusicArtist | Locked fields | changed, 2 lookups | 8D2-11071-81-18-8-0081218881BD2F31E1B88 |
        MusicArtist | Locked | changed, 0 lookups | 8D8-880-8-8--88-8-80888-888-BD8880E-B88 |
        MusicArtist | New | changed, 2 lookups | --2-11071D11-1-----1-12111-1BD2731E1B-1 |
        MusicArtist | New, locked by its local metadata | changed, 0 lookups | ----11071D11-1-----1-1-111-1BD-111-1B-1 |
        MusicArtist | New, not found anywhere | changed, 2 lookups | ------0---1--------0-------------0----1 |
        MusicArtist | New, online only | changed, 2 lookups | --2-24072D12-4-----2-42224--BD2624E2B-1 |
        MusicArtist | Nothing changed | changed, 2 lookups | 8D2-11071D81-18-8-0181218881BD2FB1E1B88 |
        MusicArtist | Replace everything | changed, 2 lookups | 8D2-11071D81-18-8-0181218881BD2F31E1B88 |
        MusicArtist | Replace everything, not found anywhere | changed, 2 lookups | 8D8-880-8-8--88-8-80888-888-BD8880E-B88 |
        MusicGenre | File changed | changed, 2 lookups | 8D2-11071D81-18-808-11218887B1F71D2788 |
        MusicGenre | Full refresh | changed, 2 lookups | 8D8-88078D81-88-808-88818887B8F78D8788 |
        MusicGenre | Local metadata changed | changed, 2 lookups | 8D2-11071D81-18-808-11218887B1F71D2788 |
        MusicGenre | Locked fields | changed, 2 lookups | 8D2-11071D81-18-808-112-8887B1F71D2788 |
        MusicGenre | Locked | changed, 0 lookups | 8D8-880-8D8--88-888-888-888-B88-8D8-88 |
        MusicGenre | New | changed, 2 lookups | --2-11071D11-1---12-112111-7B1771D27-2 |
        MusicGenre | New, locked by its local metadata | changed, 0 lookups | ----11071D11-1---10-11-111-7B1111D-7-2 |
        MusicGenre | New, not found anywhere | changed, 2 lookups | ------0---1-------0------------------2 |
        MusicGenre | New, online only | changed, 2 lookups | --2-24072D12-4----2-24222--7B4662D27-2 |
        MusicGenre | Nothing changed | changed, 2 lookups | 8D2-11071D81-18-808-11218887B1F71D2788 |
        MusicGenre | Replace everything | changed, 2 lookups | 8D2-11071D81-18-808-11218887B1F71D2788 |
        MusicGenre | Replace everything, not found anywhere | changed, 2 lookups | 8D8-880-8D8--88-888-888-888-B88-8D8-88 |
        MusicVideo | File changed | changed, 2 lookups | 1D8-B1811D871DE81-2--8-1182111818DE1FD87B1E-8D8 | Shared Actor (Role 1), Actor 1
        MusicVideo | Full refresh | changed, 2 lookups | 8D8-B8818D878DE88-8--8-1888188818DE1FD87B8E-8D8 | Shared Actor (Role 1), Actor 1
        MusicVideo | Local metadata changed | changed, 0 lookups | 1D8-B1811D871DE81-8--8-1188111818DE19987B1E-8D8 | Shared Actor (Role 1), Actor 1
        MusicVideo | Locked fields | changed, 2 lookups | 1D8-B1811D871DE81-2--8-0882118818DE1F587B1E-8D8 | Stored
        MusicVideo | Locked | changed, 0 lookups | 8D8-B88-808-8DE88-8--8--888-888-8DE-888-B8E-8D8 | Stored
        MusicVideo | New | changed, 2 lookups | 1D---1-11D-71D181-2----11-2111211DE175-7-1E--D1 | Shared Actor (Role 1), Actor 1
        MusicVideo | New, locked by its local metadata | changed, 0 lookups | 1D---1-11D-71D181------11--111-11D-111-7-1---D1 | Shared Actor (Role 1), Actor 1
        MusicVideo | New, not found anywhere | changed, 2 lookups | ---------0----18--------0---------------------1 |
        MusicVideo | New, online only | changed, 2 lookups | 2D---4-220-72D182-2-----2-22242--DE264-7-4E--D1 | Shared Actor (Role 2), Actor 2
        MusicVideo | Nothing changed | same, 0 lookups | 8D8-B88-808-8DE88-8--8--888-888-8DE-888-B8E-8D8 | Stored
        MusicVideo | Replace everything | changed, 2 lookups | 1D8-B1811D871DE81-2--8-1182111818DE1F587B1E-8D8 | Shared Actor (Role 1), Actor 1
        MusicVideo | Replace everything, not found anywhere | changed, 2 lookups | 8D8-B88-808-8DE88-8--8--888-888-8DE-888-B8E-8D8 | Stored
        Person | File changed | changed, 2 lookups | 8D2-11071D81-18-808-11218887B1F71D2788 |
        Person | Full refresh | changed, 2 lookups | 8D8-88078D81-88-808-88818887B8F78D8788 |
        Person | Local metadata changed | changed, 2 lookups | 8D2-11071D81-18-808-11218887B1F71D2788 |
        Person | Locked fields | changed, 2 lookups | 8D2-11071D81-18-808-112-8887B1F71D2788 |
        Person | Locked | changed, 0 lookups | 8D8-880-8D8--88-888-888-888-B88-8D8-88 |
        Person | New | changed, 2 lookups | --2-11071D11-1---12-112111-7B1771D27-2 |
        Person | New, locked by its local metadata | changed, 0 lookups | ----11071D11-1---10-11-111-7B1111D-7-2 |
        Person | New, not found anywhere | changed, 2 lookups | ------0---1-------0------------------2 |
        Person | New, online only | changed, 2 lookups | --2-24072D12-4----2-24222--7B4662D27-2 |
        Person | Nothing changed | changed, 2 lookups | 8D2-11071D81-18-808-11218887B1F71D2788 |
        Person | Replace everything | changed, 2 lookups | 8D2-11071D81-18-808-11218887B1F71D2788 |
        Person | Replace everything, not found anywhere | changed, 2 lookups | 8D8-880-8D8--88-888-888-888-B88-8D8-88 |
        Photo | File changed | changed, 2 lookups | 888-882-2407882784-2--8-80828482288-8DE2EC2-8D2788 |
        Photo | Full refresh | changed, 2 lookups | 888-888-8807888788-2--8-80808882888-8DE2EC8-8D8788 |
        Photo | Local metadata changed | same, 0 lookups | 888-888-880-888-88----8-8880888-888-8DE-888-8D8-88 |
        Photo | Locked fields | changed, 2 lookups | 888-882-2407882-84-2--8-80808482288-8DE2E42-8D2788 |
        Photo | Locked | changed, 0 lookups | 888-888-880-888-88----8-8880888-888-8DE-888-8D8-88 |
        Photo | New | changed, 2 lookups | ------2-2407--2744-2-------2-4-2242--DE2642--D27-2 |
        Photo | New, locked by its local metadata | changed, 2 lookups | ------2-2407--2744-2-------2-4-2242--DE2642--D27-2 |
        Photo | New, not found anywhere | changed, 2 lookups | ----------0-----4----------0---------------------2 |
        Photo | New, online only | changed, 2 lookups | ------2-2407--2744-2-------2-4-2242--DE2642--D27-2 |
        Photo | Nothing changed | same, 0 lookups | 888-888-880-888-88----8-8880888-888-8DE-888-8D8-88 |
        Photo | Replace everything | changed, 2 lookups | 888-882-2407882784-2--8-80828482288-8DE2E42-8D2788 |
        Photo | Replace everything, not found anywhere | changed, 2 lookups | 888-888-880-888-88----8-8880888-888-8DE-888-8D8-88 |
        PhotoAlbum | File changed | changed, 2 lookups | 8D2-11E71D81-18-8-0181218881BD2FB1E1B88 |
        PhotoAlbum | Full refresh | changed, 2 lookups | 8D8-88E78D81-88-8-0088818881BD8FB8E1B88 |
        PhotoAlbum | Local metadata changed | changed, 0 lookups | 8D8-11E71D81-18-8-0181818881BD8991E1B88 |
        PhotoAlbum | Locked fields | changed, 2 lookups | 8D2-11E71D81-18-8-0081218881BD2F31E1B88 |
        PhotoAlbum | Locked | changed, 0 lookups | 8D8-88E-8D8--88-8-80888-888-BD8888E-B88 |
        PhotoAlbum | New | changed, 2 lookups | --2-11171D11-1-----1-12111-1BD2731E1B-1 |
        PhotoAlbum | New, locked by its local metadata | changed, 0 lookups | ----11171D11-1-----1-1-111-1BD-111-1B-1 |
        PhotoAlbum | New, not found anywhere | changed, 2 lookups | ------1---1--------0------------------1 |
        PhotoAlbum | New, online only | changed, 2 lookups | --2-24172D12-4-----2-42224--BD2624E2B-1 |
        PhotoAlbum | Nothing changed | same, 0 lookups | 8D8-88E-8D8--88-8-80888-888-BD8888E-B88 |
        PhotoAlbum | Replace everything | changed, 2 lookups | 8D2-11E71D81-18-8-0181218881BD2F31E1B88 |
        PhotoAlbum | Replace everything, not found anywhere | changed, 2 lookups | 8D8-88E-8D8--88-8-80888-888-BD8888E-B88 |
        Playlist | File changed | changed, 2 lookups | 8D2-11E71D81-18-8-01812188118DE1FD2-B1E-8 |
        Playlist | Full refresh | changed, 2 lookups | 8D8-88E78D81-88-8-00888188118DE1FD0-B8E-8 |
        Playlist | Local metadata changed | changed, 0 lookups | 8D8-11E71D81-18-8-01818188118DE1998-B1E-8 |
        Playlist | Locked fields | changed, 2 lookups | 8D2-11E71D81-18-8-00812188118DE1F52-B1E-8 |
        Playlist | Locked | changed, 0 lookups | 8D8-88E-8D8--88-8-80888-88E-8DE-880-B8E-8 |
        Playlist | New | changed, 2 lookups | --2-11171D11-1-----1-12111111DE1752-B1E-4 |
        Playlist | New, locked by its local metadata | changed, 0 lookups | ----11171D11-1-----1-1-111111D-1110-B1--4 |
        Playlist | New, not found anywhere | changed, 2 lookups | ------1---1--------0------1-------0-----4 |
        Playlist | New, online only | changed, 2 lookups | --2-24172D12-4-----2-422241--DE2642-B4E-4 |
        Playlist | Nothing changed | same, 0 lookups | 8D8-88E-8D8--88-8-80888-88E-8DE-888-B8E-8 |
        Playlist | Replace everything | changed, 2 lookups | 8D2-11E71D81-18-8-01812188118DE1F52-B1E-8 |
        Playlist | Replace everything, not found anywhere | changed, 2 lookups | 8D8-88E-8-8--88-8-80888-88E-8DE-880--8E-8 |
        Season | File changed | changed, 2 lookups | 8D2-11E71D81-18-8-0181218881BD2FB1871D88 | Shared Actor (Role 1), Actor 1
        Season | Full refresh | changed, 2 lookups | 8D8-88E78D81-88-8-0088818881BD8FB8878D88 | Shared Actor (Role 1), Actor 1
        Season | Local metadata changed | changed, 0 lookups | 8D8-11E71D81-18-8-0181818881BD8991871D88 | Shared Actor (Role 1), Actor 1
        Season | Locked fields | changed, 2 lookups | 8D2-11E71D81-18-8-0081218881BD2F31871D88 | Stored
        Season | Locked | changed, 0 lookups | 8D8-88E-8D8--88-8-80888-888-BD88888-8D88 | Stored
        Season | New | changed, 2 lookups | --2-11171D11-1-----1-12111-1BD2731-71D-8 | Shared Actor (Role 1), Actor 1
        Season | New, locked by its local metadata | changed, 0 lookups | ----11171D11-1-----1-1-111-1BD-111-71D-8 | Shared Actor (Role 1), Actor 1
        Season | New, not found anywhere | changed, 2 lookups | ------1---1--0-----0-------------------8 |
        Season | New, online only | changed, 2 lookups | --2-24172D12-4-----2-42224--BD2624-72D-8 | Shared Actor (Role 2), Actor 2
        Season | Nothing changed | same, 0 lookups | 8D8-88E-8D8--88-8-80888-888-BD88888-8D88 | Stored
        Season | Replace everything | changed, 2 lookups | 8D2-11E71D81-18-8-0181218881BD2F31871D88 | Shared Actor (Role 1), Actor 1
        Season | Replace everything, not found anywhere | changed, 2 lookups | 8D8-88E-8D8--88-8-80888-888-BD88888-8D88 | Stored
        Series | File changed | changed, 2 lookups | 118-1821B1E1B82-1----02-11218887B1F71DE1B88 | Shared Actor (Role 1), Actor 1
        Series | Full refresh | changed, 2 lookups | 888-8881B8E1B88-8----08-88818887B8F78DE1B88 | Shared Actor (Role 1), Actor 1
        Series | Local metadata changed | changed, 0 lookups | 118-1881B1E1B88-1----08-11818887B1911DE1B88 | Shared Actor (Role 1), Actor 1
        Series | Locked fields | changed, 2 lookups | 118-1821B1E1B82-1----08-112-8887B1F71DE1B88 | Stored
        Series | Locked | changed, 0 lookups | 888-888-B8E-B88-8----88-888-888-B88-8DE-B88 | Stored
        Series | New | changed, 2 lookups | 11--1-21B1E1B22-1----12-112111-7B1771DE1B-1 | Shared Actor (Role 1), Actor 1
        Series | New, locked by its local metadata | changed, 0 lookups | 11--1--1B1-1B2--1----10-11-111-7B1111D-1B-1 | Shared Actor (Role 1), Actor 1
        Series | New, not found anywhere | changed, 2 lookups | --------4----2--------0-------------------1 |
        Series | New, online only | changed, 2 lookups | 24--2-2244E2B22-2-----2-24222--7B4662DE2B-1 | Shared Actor (Role 2), Actor 2
        Series | Nothing changed | same, 0 lookups | 888-888-B8E-B88-8----88-888-888-B88-8DE-B88 | Stored
        Series | Replace everything | changed, 2 lookups | 118-1821B1E1B82-1----02-11218887B1F71DE1B88 | Shared Actor (Role 1), Actor 1
        Series | Replace everything, not found anywhere | changed, 2 lookups | 888-888-B8E-B88-8----88-888-888-B88-8DE-B88 | Stored
        Studio | File changed | changed, 2 lookups | 8D2-11071D81-18-808-11218887B1F71D2788 |
        Studio | Full refresh | changed, 2 lookups | 8D8-88078D81-88-808-88818887B8F78D8788 |
        Studio | Local metadata changed | changed, 2 lookups | 8D2-11071D81-18-808-11218887B1F71D2788 |
        Studio | Locked fields | changed, 2 lookups | 8D2-11071D81-18-808-112-8887B1F71D2788 |
        Studio | Locked | changed, 0 lookups | 8D8-880-8D8--88-888-888-888-B88-8D8-88 |
        Studio | New | changed, 2 lookups | --2-11071D11-1---12-112111-7B1771D27-2 |
        Studio | New, locked by its local metadata | changed, 0 lookups | ----11071D11-1---10-11-111-7B1111D-7-2 |
        Studio | New, not found anywhere | changed, 2 lookups | ------0---1-------0------------------2 |
        Studio | New, online only | changed, 2 lookups | --2-24072D12-4----2-24222--7B4662D27-2 |
        Studio | Nothing changed | changed, 2 lookups | 8D2-11071D81-18-808-11218887B1F71D2788 |
        Studio | Replace everything | changed, 2 lookups | 8D2-11071D81-18-808-11218887B1F71D2788 |
        Studio | Replace everything, not found anywhere | changed, 2 lookups | 8D8-880-8D8--88-888-888-888-B88-8D8-88 |
        Trailer | File changed | changed, 2 lookups | 88E-1821B8E1BD81-18-8-0181211881BD2FB8E-1DE-0D8 | Shared Actor (Role 1), Actor 1
        Trailer | Full refresh | changed, 2 lookups | 88E-8881B8E1BD81-88-8-0088818881BD8FB8E-8DE-0D8 | Shared Actor (Role 1), Actor 1
        Trailer | Local metadata changed | changed, 0 lookups | 88E-1881B8E1BD81-18-8-0181811881BD8998E-1DE-0D8 | Shared Actor (Role 1), Actor 1
        Trailer | Locked fields | changed, 2 lookups | 88E-1821B8E1BD81-18-8-0081218881BD2F38E-1DE-0D8 | Stored
        Trailer | Locked | changed, 0 lookups | 88E-888-08E-BD8--88-8-80888-888-BD8888E-8DE-8D8 | Stored
        Trailer | New | changed, 2 lookups | ----1-21B-E1B211-1-----1-12111-1BD273-E-1D--0D1 | Shared Actor (Role 1), Actor 1
        Trailer | New, locked by its local metadata | changed, 0 lookups | ----1--1B--1B211-1-----1-1-111-1BD-11---1D--0D1 | Shared Actor (Role 1), Actor 1
        Trailer | New, not found anywhere | changed, 2 lookups | --------0----21--------0----------------------1 |
        Trailer | New, online only | changed, 2 lookups | ----2-220-E2B212-4-----2-42224--BD262-E-2D--0D1 | Shared Actor (Role 2), Actor 2
        Trailer | Nothing changed | same, 0 lookups | 88E-888-08E-BD8--88-8-80888-888-BD8888E-8DE-8D8 | Stored
        Trailer | Replace everything | changed, 2 lookups | 88E-1821B8E1BD81-18-8-0181211881BD2F38E-1DE-0D8 | Shared Actor (Role 1), Actor 1
        Trailer | Replace everything, not found anywhere | changed, 2 lookups | 88E-888-08E-BD8--88-8-80888-888-BD8888E-8DE-8D8 | Stored
        Video | File changed | changed, 2 lookups | 88E-1821B8E1BD81-18-8-0181211881BD2FB8E-1DE-B8 | Shared Actor (Role 1), Actor 1
        Video | Full refresh | changed, 2 lookups | 88E-8881B8E1BD81-88-8-0088818881BD8FB8E-8DE-B8 | Shared Actor (Role 1), Actor 1
        Video | Local metadata changed | changed, 0 lookups | 88E-1881B8E1BD81-18-8-0181811881BD8998E-1DE-B8 | Shared Actor (Role 1), Actor 1
        Video | Locked fields | changed, 2 lookups | 88E-1821B8E1BD81-18-8-0081218881BD2F38E-1DE-B8 | Stored
        Video | Locked | changed, 0 lookups | 88E-888-08E-BD8--88-8-80888-888-BD8888E-8DE-B8 | Stored
        Video | New | changed, 2 lookups | ----1-21B-E1B211-1-----1-12111-1BD273-E-1D--B2 | Shared Actor (Role 1), Actor 1
        Video | New, locked by its local metadata | changed, 0 lookups | ----1--1B--1B211-1-----1-1-111-1BD-11---1D--B2 | Shared Actor (Role 1), Actor 1
        Video | New, not found anywhere | changed, 2 lookups | --------0----21--------0---------------------2 |
        Video | New, online only | changed, 2 lookups | ----2-220-E2B212-4-----2-42224--BD262-E-2D--B2 | Shared Actor (Role 2), Actor 2
        Video | Nothing changed | same, 0 lookups | 88E-888-08E-BD8--88-8-80888-888-BD8888E-8DE-B8 | Stored
        Video | Replace everything | changed, 2 lookups | 88E-1821B8E1BD81-18-8-0181211881BD2F38E-1DE-B8 | Shared Actor (Role 1), Actor 1
        Video | Replace everything, not found anywhere | changed, 2 lookups | 88E-888-08E-BD8--88-8-80888-888-BD8888E-8DE-B8 | Stored
        Year | File changed | changed, 2 lookups | 8D2-11071D81-18-808-11218887B1F71D2788 |
        Year | Full refresh | changed, 2 lookups | 8D8-88078D81-88-808-88818887B8F78D8788 |
        Year | Local metadata changed | changed, 2 lookups | 8D2-11071D81-18-808-11218887B1F71D2788 |
        Year | Locked fields | changed, 2 lookups | 8D2-11071D81-18-808-112-8887B1F71D2788 |
        Year | Locked | changed, 0 lookups | 8D8-880-8D8--88-888-888-888-B88-8D8-88 |
        Year | New | changed, 2 lookups | --2-11071D11-1---12-112111-7B1771D27-2 |
        Year | New, locked by its local metadata | changed, 0 lookups | ----11071D11-1---10-11-111-7B1111D-7-2 |
        Year | New, not found anywhere | changed, 2 lookups | ------0---1-------0------------------2 |
        Year | New, online only | changed, 2 lookups | --2-24072D12-4----2-24222--7B4662D27-2 |
        Year | Nothing changed | changed, 2 lookups | 8D2-11071D81-18-808-11218887B1F71D2788 |
        Year | Replace everything | changed, 2 lookups | 8D2-11071D81-18-808-11218887B1F71D2788 |
        Year | Replace everything, not found anywhere | changed, 2 lookups | 8D8-880-8D8--88-888-888-888-B88-8D8-88 |
        """;
}
