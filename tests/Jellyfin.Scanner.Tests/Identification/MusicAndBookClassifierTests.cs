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
    [InlineData("Shelf - Carrie.mp3", "Shelf - It.mp3", "Shelf - Misery.mp3")]
    [InlineData("Children of Shelf.mp3", "Shelf Messiah.mp3", "Shelf.mp3")]
    [InlineData("7 Habits.mp3", "7 Years.mp3")]
    [InlineData("CD1 - 01.mp3", "CD1 - 02.mp3", "CD2 - 01.mp3")]
    public async Task AudioBooks_WithSimilarTitles_StaySeparate(params string[] books)
    {
        using var host = new IdentificationHost(CollectionType.books, books.Select(b => "Shelf/" + b));

        Assert.Equal(
            books.Select(b => $"AudioBook | Shelf/{b} | {b.Replace(".mp3", string.Empty, StringComparison.Ordinal)} | In: Folder(Shelf)"),
            await host.DescribeAsync());
    }

    // Chapters are sorted by number and then by name. That is only wrong if the numbers start again, so then they have none.
    [Theory]
    [InlineData("1-01 The Beginning.mp3 = 1", "1-02 The Middle.mp3 = 1", "2-01 The End.mp3 = 2")]
    [InlineData("1 - The Beginning.mp3 = 1", "2 - A Letter.mp3 = 2", "2 - The Middle.mp3 = 2", "10 - The End.mp3 = 10")]
    [InlineData("CD1 Chapter 1.mp3", "CD1 Chapter 2.mp3", "CD2 Chapter 1.mp3")]
    public async Task AudioBookChapters_WithTheSameNumber_AreAllThereAndInOrder(params string[] chapters)
    {
        var files = chapters.Select(c => c.Split(" = ")).ToList();
        using var host = new IdentificationHost(CollectionType.books, files.Select(f => "Emma/" + f[0]));

        Assert.Equal(
            files
                .Select(f => $"AudioBook | Emma/{f[0]} | {f[0].Replace(".mp3", string.Empty, StringComparison.Ordinal)}{(f.Length > 1 ? " | Index: " + f[1] : null)} | In: AudioBook(Emma)")
                .Order(StringComparer.Ordinal),
            (await host.DescribeAsync()).Order(StringComparer.Ordinal));
    }

    // It describes the audio file next to it, so everything has to be as if it was not there.
    [Theory]
    [InlineData("Dune/Dune.mp3", "Dune/Dune.cue")]
    [InlineData("Dune/Dune.aac", "Dune/Dune.cue")]
    [InlineData("Dune (1965)/scan.m4b", "Dune (1965)/scan.CUE")]
    [InlineData("Frank Herbert/Dune.mp3 | Frank Herbert/Messiah.mp3", "Frank Herbert/Dune.cue | Frank Herbert/Messiah.cue")]
    [InlineData("Emma/Chapter 1.mp3 | Emma/Chapter 2.mp3", "Emma/Chapter 1.cue | Emma/Chapter 2.cue")]
    [InlineData("Emma/Emma.m4b | Emma/Emma.mp3", "Emma/Emma.cue")]
    [InlineData("Emma/CD1/01.mp3 | Emma/CD2/01.mp3", "Emma/Emma.cue")]
    [InlineData("Emma/CD1/CD1.mp3 | Emma/CD2/CD2.mp3", "Emma/CD1/CD1.cue | Emma/CD2/CD2.cue")]
    [InlineData("Emma.mp3", "Emma.cue")]
    public async Task AudioBooks_DoNotDependOnTheirCueSheets(string books, string cueSheets)
    {
        using var expected = new IdentificationHost(CollectionType.books, books.Split(" | "));
        using var host = new IdentificationHost(CollectionType.books, [.. books.Split(" | "), .. cueSheets.Split(" | ")]);

        var lines = await expected.DescribeAsync();
        Assert.NotEmpty(lines);
        Assert.Equal(lines, await host.DescribeAsync());
    }

    [Fact]
    public async Task AudioBookChapter_InTwoFormats_IsOneChapter()
    {
        using var host = new IdentificationHost(CollectionType.books, "Emma/1-01.m4b", "Emma/1-01.mp3", "Emma/1-02.mp3", "Emma/2-01.mp3");

        var lines = (await host.DescribeAsync()).ToList();
        Assert.Equal(3, lines.Count);
        Assert.Contains("Versions: Emma/1-01.mp3", Assert.Single(lines, l => l.Contains("Emma/1-01.m4b |", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AudioBook_InTwoFormats_IsOneBook()
    {
        using var host = new IdentificationHost(CollectionType.books, "Catch 22/Catch 22.mp3", "Catch 22/Catch 22.m4b");

        var line = Assert.Single(await host.DescribeAsync());
        Assert.Contains("Versions: Catch 22/Catch 22.mp3", line, StringComparison.Ordinal);
    }

    // For example, the "data" folder of Calibre. What is in an extras folder is never a book of its own.
    [Theory]
    [InlineData("Dune (1965)/scan.epub", "Dune (1965)/data/notes.txt")]
    [InlineData("Dune (1965)/scan.epub", "Dune (1965)/Artwork/Front/cover.jpg")]
    [InlineData("Dune (1965)/scan.epub", "Dune (1965)/extras/Interview.mp3")]
    [InlineData("Dune (1965)/scan.epub", "Dune (1965)/data/extras/Interview.mp3")]
    [InlineData("Dune (1965)/scan.mp3", "Dune (1965)/Artwork/back.jpg")]
    [InlineData("Dune (1965)/scan.mp3", "Dune (1965)/Artwork/scan.cue")]
    [InlineData("Dune (1965)/scan.mp3 | Dune (1965)/scan.m4b", "Dune (1965)/Artwork/back.jpg")]
    [InlineData("Dune (1965)/scan.mp3 | Dune (1965)/scan.epub", "Dune (1965)/Artwork/back.jpg")]
    [InlineData("Frank Herbert/Dune (1965)/scan.epub", "Frank Herbert/Dune (1965)/data/notes.txt")]
    [InlineData("Emma/Chapter 1.mp3 | Emma/Chapter 2.mp3", "Emma/Artwork/back.jpg")]
    [InlineData("Emma/CD1/01.mp3 | Emma/CD2/01.mp3", "Emma/Artwork/back.jpg")]
    public async Task Books_DoNotDependOnSubfoldersWithoutBooks(string books, string otherFile)
    {
        using var expected = new IdentificationHost(CollectionType.books, books.Split(" | "));
        using var host = new IdentificationHost(CollectionType.books, [.. books.Split(" | "), otherFile]);

        var lines = await expected.DescribeAsync();
        Assert.NotEmpty(lines);
        Assert.Equal(lines, await host.DescribeAsync());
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
