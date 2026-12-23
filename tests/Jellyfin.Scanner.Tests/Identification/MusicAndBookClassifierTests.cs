using System;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Xunit;

namespace Jellyfin.Scanner.Tests.Identification;

public class MusicAndBookClassifierTests
{
    [Fact]
    public async Task Music_ArtistsAndAlbums()
    {
        using var host = new IdentificationHost(
            CollectionType.music,
            "Abba/Gold/01.mp3",
            "Abba/Gold/Gold.cue",
            "Abba/Loose.mp3",
            "Beck/albums/Odelay/01.mp3",
            "Cher/artist.nfo",
            "Cher/Demo.mp3",
            "Cher/Live/CD1/01.mp3",
            "Cher/Live/Bonus/01.mp3",
            "Single Album/01.mp3",
            "Opus/CD1/01.mp3",
            "Opus/CD2/01.mp3",
            "Opus Plus/CD1/01.mp3",
            "Opus Plus/Bonus/01.mp3");

        Assert.Equal(
            [
                "Audio | Abba/Gold/01.mp3 | 01 | In: MusicArtist(Abba), MusicAlbum(Abba/Gold)",
                "Audio | Abba/Loose.mp3 | Loose | In: MusicArtist(Abba)",
                "Audio | Beck/albums/Odelay/01.mp3 | 01 | In: MusicArtist(Beck), Folder(Beck/albums), MusicAlbum(Beck/albums/Odelay)",
                "Audio | Cher/Demo.mp3 | Demo | In: MusicArtist(Cher)",
                "Audio | Cher/Live/Bonus/01.mp3 | 01 | In: MusicArtist(Cher), Folder(Cher/Live), MusicAlbum(Cher/Live/Bonus)",
                "Audio | Cher/Live/CD1/01.mp3 | 01 | In: MusicArtist(Cher), Folder(Cher/Live), MusicAlbum(Cher/Live/CD1)",
                "Audio | Opus Plus/Bonus/01.mp3 | 01 | In: MusicArtist(Opus Plus), MusicAlbum(Opus Plus/Bonus)",
                "Audio | Opus Plus/CD1/01.mp3 | 01 | In: MusicArtist(Opus Plus), MusicAlbum(Opus Plus/CD1)",
                "Audio | Opus/CD1/01.mp3 | 01 | In: MusicAlbum(Opus), Folder(Opus/CD1)",
                "Audio | Opus/CD2/01.mp3 | 01 | In: MusicAlbum(Opus), Folder(Opus/CD2)",
                "Audio | Single Album/01.mp3 | 01 | In: MusicAlbum(Single Album)"
            ],
            await host.DescribeAsync());
    }

    [Fact]
    public async Task MixedLibrary_ExtensionOfBothKinds_IsVideo()
    {
        using var host = new IdentificationHost(null, "Clip.3gp", "Song.flac");

        Assert.Equal(["Movie | Clip.3gp | Clip", "Audio | Song.flac | Song"], await host.DescribeAsync());
    }

    [Fact]
    public async Task AudioBooks_AreGroupedByBook()
    {
        using var host = new IdentificationHost(
            CollectionType.books,
            "Dune (1965)/01 - Arrakis.mp3",
            "Dune (1965)/02 - Muad'Dib.mp3",
            "Dune (1965)/02 - Muad'Dib.m4b",
            "Emma/Disc 1/Track 1.mp3",
            "Emma/Disc 2/Track 1.mp3",
            "Classics/Catch 22.mp3",
            "Classics/Fahrenheit 451.mp3",
            "It/It 1.mp3",
            "It/It 2.mp3",
            "It/It.mp3",
            "Ubik (1969)/Ubik.m4b",
            "Ubik (1969)/Ubik.epub",
            "Ubik (1969)/cover.jpg",
            "Chapter 1.mp3",
            "Chapter 2.mp3");

        Assert.Equal(
            [
                "AudioBook | Chapter 1.mp3 | Chapter 1",
                "AudioBook | Chapter 2.mp3 | Chapter 2",
                "AudioBook | Classics/Catch 22.mp3 | Catch 22 | In: Folder(Classics)",
                "AudioBook | Classics/Fahrenheit 451.mp3 | Fahrenheit 451 | In: Folder(Classics)",
                "AudioBook | Dune (1965)/01 - Arrakis.mp3 | 01 - Arrakis | Index: 1 | In: AudioBook(Dune (1965))",
                "AudioBook | Dune (1965)/02 - Muad'Dib.m4b | 02 - Muad'Dib | Index: 2 | Versions: Dune (1965)/02 - Muad'Dib.mp3 | In: AudioBook(Dune (1965))",
                "AudioBook | Emma/Disc 1/Track 1.mp3 | Track 1 | Season: 1 | In: AudioBook(Emma)",
                "AudioBook | Emma/Disc 2/Track 1.mp3 | Track 1 | Season: 2 | In: AudioBook(Emma)",
                "AudioBook | It/It 1.mp3 | It 1 | Index: 1 | In: AudioBook(It)",
                "AudioBook | It/It 2.mp3 | It 2 | Index: 2 | In: AudioBook(It)",
                "AudioBook | It/It.mp3 | It | In: AudioBook(It)",
                "Book | Ubik (1969)/Ubik.epub | Ubik | Year: 1969",
                "AudioBook | Ubik (1969)/Ubik.m4b | Ubik (1969) | Year: 1969"
            ],
            await host.DescribeAsync());
    }

    [Theory]
    [InlineData("Room 22.mp3", "Ward 22.mp3")]
    [InlineData("Fahrenheit 451.mp3", "Room 22.mp3", "Ward 22.mp3")]
    [InlineData("Room 22.mp3", "Shelf Life.mp3", "Shelf.mp3")]
    public async Task AudioBooks_WithSimilarTitles_StaySeparate(params string[] books)
    {
        using var host = new IdentificationHost(CollectionType.books, books.Select(b => "Shelf/" + b));

        Assert.Equal(
            books.Select(b => $"AudioBook | Shelf/{b} | {b.Replace(".mp3", string.Empty, StringComparison.Ordinal)} | In: Folder(Shelf)"),
            await host.DescribeAsync());
    }

    [Fact]
    public async Task AudioBook_InTwoFormats_IsOneBook()
    {
        using var host = new IdentificationHost(CollectionType.books, "Catch 22/Catch 22.mp3", "Catch 22/Catch 22.m4b");

        var line = Assert.Single(await host.DescribeAsync());
        Assert.Contains("Versions: Catch 22/Catch 22.mp3", line, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Books_AreNamedAfterFolderIfAlone()
    {
        using var host = new IdentificationHost(
            CollectionType.books,
            "Saga #12 (2013)/file.cbz",
            "Saga/Saga #1 (2012).cbz",
            "Saga/Saga #2 (2012).cbz",
            "Frank Herbert/Dune (1965).epub",
            "Frank Herbert/Messiah/Messiah.epub",
            "Emma (1815).pdf");

        Assert.Equal(
            [
                "Book | Emma (1815).pdf | Emma | Year: 1815",
                "Book | Frank Herbert/Dune (1965).epub | Dune | Year: 1965 | Series: Frank Herbert | In: Folder(Frank Herbert)",
                "Book | Frank Herbert/Messiah/Messiah.epub | Messiah | In: Folder(Frank Herbert)",
                "Book | Saga #12 (2013)/file.cbz | Saga #12 (2013) | Year: 2013 | Series: Saga | Index: 12",
                "Book | Saga/Saga #1 (2012).cbz | Saga #1 (2012) | Year: 2012 | Series: Saga | Index: 1 | In: Folder(Saga)",
                "Book | Saga/Saga #2 (2012).cbz | Saga #2 (2012) | Year: 2012 | Series: Saga | Index: 2 | In: Folder(Saga)"
            ],
            await host.DescribeAsync());
    }
}
