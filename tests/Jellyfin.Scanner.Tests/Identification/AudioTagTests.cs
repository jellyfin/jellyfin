using System;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Identification.Tags;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.FileScan;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Scanner.Tests.Identification;

public class AudioTagTests
{
    private static readonly ScannedFile _file = new() { Path = "/x.mp3", LibraryId = Guid.NewGuid() };

    [Fact]
    public async Task Tags_ReplaceWhatThePathSays()
    {
        using var host = new IdentificationHost(CollectionType.music, "Abba/Gold/01.mp3", "Abba/Gold/02.mp3")
            .WithTags(
                "Abba/Gold/01.mp3",
                ("TIT2", "Dancing Queen"),
                ("TPE1", "Abba"),
                ("TPE2", "Various"),
                ("TALB", "Gold: Greatest Hits"),
                ("TRCK", "3/19"),
                ("TPOS", "2/2"),
                ("TDRC", "1992"));

        var results = await host.RunAsync();
        var tagged = results[0].Result!.Best;

        Assert.Equal(("Dancing Queen", "Gold: Greatest Hits", 3, 2, 1992), (tagged.Info.Name, tagged.Info.Album, tagged.Info.IndexNumber, tagged.Info.ParentIndexNumber, tagged.Info.Year));
        Assert.Equal(["Abba"], tagged.Info.Artists);
        Assert.Equal(["Various"], tagged.Info.AlbumArtists);
        Assert.Equal([ContainerKind.MusicArtist, ContainerKind.MusicAlbum], tagged.Containers.Select(c => c.Kind));

        Assert.Equal(("02", null, null), (results[1].Result!.Best.Info.Name, results[1].Result!.Best.Info.Album, results[1].Result!.Best.Info.IndexNumber));
        Assert.False(results[0].Result!.IsAmbiguous);
    }

    [Fact]
    public async Task Tags_OfAudioBook_KeepItsKind()
    {
        using var host = new IdentificationHost(CollectionType.books, "Dune/Dune.mp3").WithTags("Dune/Dune.mp3", ("TIT2", "Dune"), ("TPE1", "Frank Herbert"));

        var candidate = await host.GetBestAsync("Dune/Dune.mp3");

        Assert.Equal(MediaKind.AudioBook, candidate.Kind);
        Assert.Equal(["Frank Herbert"], candidate.Info.AlbumArtists);
    }

    [Theory]
    [InlineData(false, false, "AC/DC; Abba", "Second")]
    [InlineData(false, true, "AC/DC|Abba", "Second")]
    [InlineData(true, false, "One; Two", "Three")]
    public void Artists_AreSplitAsConfigured(bool preferListTag, bool useDelimiters, string expectedArtists, string expectedAlbumArtists)
    {
        var content = Id3Tag.Create(("TPE1", "AC/DC; Abba"), ("TPE2", "Second"), ("TXXX:ARTISTS", "One; Two"), ("TXXX:ALBUMARTISTS", "Three"));
        var options = new LibraryOptions
        {
            PreferNonstandardArtistsTag = preferListTag,
            UseCustomTagDelimiters = useDelimiters,
            CustomTagDelimiters = ["/", ";"],
            DelimiterWhitelist = ["AC/DC"]
        };

        var info = CreateReader(content).Read(_file, CreateContext(options))!;

        Assert.Equal(expectedArtists, string.Join('|', info.Artists));
        Assert.Equal(expectedAlbumArtists, string.Join('|', info.AlbumArtists));
    }

    [Fact]
    public void Text_AfterNullCharacter_IsDropped()
    {
        var reader = new AudioTagReader(
            _ => new ATL.Track(new System.IO.MemoryStream(Id3Tag.Create()), ".mp3") { Album = "Title\0garbage" },
            NullLogger<AudioTagReader>.Instance);

        Assert.Equal("Title", reader.Read(_file, CreateContext(new LibraryOptions()))!.Album);
    }

    [Fact]
    public void BrokenFile_GivesNothing()
        => Assert.Null(new AudioTagReader(_ => throw new InvalidOperationException(), NullLogger<AudioTagReader>.Instance).Read(_file, CreateContext(new LibraryOptions())));

    [Theory]
    [InlineData(FileChangeKind.New, true)]
    [InlineData(FileChangeKind.Changed, true)]
    [InlineData(FileChangeKind.Unchanged, false)]
    public void UnchangedFile_IsNotOpened(FileChangeKind changeKind, bool expected)
    {
        using var host = new IdentificationHost(CollectionType.music);
        var classifier = new AudioTagClassifier(new Emby.Naming.Common.NamingOptions(), CreateReader([]));

        Assert.Equal(expected, classifier.CanClassify(new ScannedFile { Path = "/x.mp3", LibraryId = Guid.Empty, ChangeKind = changeKind }, host.Context));
    }

    private static ScanContext CreateContext(LibraryOptions options)
    {
        var context = ScanContextFactory.Create(new InMemoryFileSystem(), "/");
        return new ScanContext(context.Request, context.Root with { LibraryOptions = options }, context.Scope, context.DirectoryService);
    }

    private static AudioTagReader CreateReader(byte[] content)
        => new(_ => new ATL.Track(new System.IO.MemoryStream(content), ".mp3"), NullLogger<AudioTagReader>.Instance);
}
