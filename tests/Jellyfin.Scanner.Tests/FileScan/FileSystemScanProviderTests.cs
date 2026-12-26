using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Naming.Common;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.FileScan;
using Jellyfin.Scanner.FileScan.Ignore;
using Jellyfin.Scanner.FileScan.Subtitles;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.FileScan;

public class FileSystemScanProviderTests
{
    private static readonly string _root = Path.Combine(FixtureLibrary.MemoryRoot, "media", "Test");

    /// <summary>
    /// Gets the files to find per fixture library, as <c>path &lt; sidecar, sidecar</c>. A trailing slash marks a disc folder.
    /// </summary>
    public static TheoryData<string, string> FixtureData => new()
    {
        {
            "Movies",
            """
            Avatar (2009)/Avatar (2009).3d.hsbs.mkv
            Blade Runner (1982)/Blade Runner (1982) - Final Cut.mkv
            Blade Runner (1982)/Blade Runner (1982) - Theatrical.mkv
            Dune (2021)/
            Inception (2010)/Inception (2010)-sample.mkv
            Inception (2010)/Inception (2010)-trailer.mkv
            Inception (2010)/Inception (2010).mkv < movie.nfo, poster.jpg
            Inception (2010)/extras/Behind the Scenes.mkv
            Inception (2010)/featurettes/Dream Levels.mkv
            Inception (2010)/trailers/Teaser.mkv
            Kill Bill Vol. 1 (2003)/Kill Bill Vol. 1 (2003)-cd1.avi
            Kill Bill Vol. 1 (2003)/Kill Bill Vol. 1 (2003)-cd2.avi
            Loose Movie (2015).mp4
            Remote Movie (2020)/Remote Movie (2020).strm
            Star Wars [boxset]/Star Wars (1977)/Star Wars (1977).mkv
            Star Wars [boxset]/The Empire Strikes Back (1980)/The Empire Strikes Back (1980).mkv
            Stub Movie (2005)/Stub Movie (2005).dvd.disc
            The Matrix (1999)/
            """
        },
        {
            "Tv",
            """
            Breaking Bad (2008)/Season 01/Breaking Bad S01E01.mkv < Breaking Bad S01E01.nfo, season.nfo
            Breaking Bad (2008)/Season 01/Breaking Bad S01E02-E03.mkv < season.nfo
            Breaking Bad (2008)/Season 02/Breaking Bad S02E01.mkv
            Breaking Bad (2008)/Specials/Breaking Bad S00E01.mkv
            Breaking Bad (2008)/extras/Cast Interview.mkv
            Daily Show/Daily Show 2020-01-15.mkv
            Firefly/Firefly S01E01.mkv
            Firefly/Firefly S01E02.mkv
            Firefly/Firefly S01E03 sample.mkv
            One Piece/One Piece - 001.mkv
            One Piece/One Piece - 002.mkv
            """
        },
        {
            "Music",
            """
            Artist A/Album One (2001)/01 - Track One.mp3 < album.nfo, folder.jpg
            Artist A/Album One (2001)/02 - Track Two.mp3 < album.nfo, folder.jpg
            Artist B/Double Album/CD1/01 - Opening.flac
            Artist B/Double Album/CD1/02 - Middle.flac
            Artist B/Double Album/CD2/01 - Closing.flac
            Loose Track.mp3
            Various Artists/Compilation Hits/01 - Hit One.mp3
            Various Artists/Compilation Hits/02 - Hit Two.mp3
            """
        },
        {
            "Books",
            """
            Audiobooks/Dune Audiobook/Dune Audiobook - Chapter 01.mp3
            Audiobooks/Dune Audiobook/Dune Audiobook - Chapter 02.mp3
            Audiobooks/Single File Book/Single File Book.m4b
            Comics/Fixture Comic 001.cbz
            Frank Herbert/Dune/Dune.pdf
            J. R. R. Tolkien/The Hobbit/The Hobbit.epub
            """
        },
        {
            "Photos",
            """
            Loose Photo.jpg
            Vacation 2020/Day 2/Clip 01.mp4
            Vacation 2020/Day 2/IMG_0003.jpg
            Vacation 2020/IMG_0001.jpg
            Vacation 2020/IMG_0002.png
            """
        },
        {
            "Mixed",
            """
            Home Video.mp4
            Some Movie (2015)/Some Movie (2015).mkv
            Some Show/Season 1/Some Show S01E01.mkv
            Some Show/Season 1/Some Show S01E02.mkv
            Songs/Song.mp3
            """
        }
    };

    [Theory]
    [MemberData(nameof(FixtureData))]
    public async Task ScanAsync_FixtureLibrary_FindsMediaFiles(string libraryName, string expected)
    {
        var library = FixtureLibrary.All.Single(l => l.Name == libraryName);

        var found = await ScanAsync(library.RootPath, library.CollectionType, library.Files);

        Assert.Equal(expected.Split('\n', StringSplitOptions.TrimEntries), found);
    }

    [Fact]
    public async Task ScanAsync_Sidecars_GoToLongestMatchingName()
    {
        var found = await ScanAsync(
            _root,
            CollectionType.movies,
            [
                "Show/Part 1.mkv",
                "Show/Part 1-extended.mkv",
                "Show/Part 1.en.srt",
                "Show/Part 1-extended.en.srt",
                "Show/Part 1-poster.jpg",
                "Show/Part 10.srt",
                "Show/Part 1.txt",
                "Show/readme.txt",
                "Show/show.nfo"
            ]);

        Assert.Equal(
            [
                "Show/Part 1-extended.mkv < Part 1-extended.en.srt",
                "Show/Part 1.mkv < Part 1-poster.jpg, Part 1.en.srt, Part 1.txt, show.nfo"
            ],
            found);
    }

    [Fact]
    public async Task ScanAsync_SidecarsInLibraryRoot_OnlyMatchByName()
    {
        var found = await ScanAsync(_root, CollectionType.movies, ["Up.mkv", "Up.nfo", "folder.jpg"]);

        Assert.Equal(["Up.mkv < Up.nfo"], found);
    }

    [Theory]
    [InlineData(CollectionType.photos, true, true)]
    [InlineData(CollectionType.photos, false, true)]
    [InlineData(CollectionType.homevideos, true, true)]
    [InlineData(CollectionType.homevideos, false, false)]
    [InlineData(CollectionType.movies, true, false)]
    [InlineData(null, true, false)]
    public async Task ScanAsync_Image_IsOnlyAFileOfItsOwnInALibraryWithPhotos(CollectionType? type, bool arePhotosEnabled, bool isFile)
    {
        var fileSystem = CreateFileSystem(_root, ["Trip/Clip.mp4", "Trip/Beach.jpg"]);
        var context = ScanContextFactory.Create(fileSystem, _root, type);
        context.LibraryOptions.EnablePhotos = arePhotosEnabled;

        var files = (await ScanAsync(fileSystem, context)).ToDictionary(f => Path.GetFileName(f.Path), f => f.SidecarPaths.Select(Path.GetFileName));

        Assert.Equal(isFile, files.ContainsKey("Beach.jpg"));
        Assert.Equal(isFile ? [] : ["Beach.jpg"], files["Clip.mp4"]);
    }

    [Fact]
    public async Task ScanAsync_PhotoOfVideo_IsSidecar()
    {
        var found = await ScanAsync(_root, CollectionType.photos, ["Trip/Clip.mp4", "Trip/Clip.jpg", "Trip/Beach.jpg"]);

        Assert.Equal(["Trip/Beach.jpg", "Trip/Clip.mp4 < Clip.jpg"], found);
    }

    [Fact]
    public async Task ScanAsync_DiscFolders_AreOneFile()
    {
        var found = await ScanAsync(
            _root,
            CollectionType.movies,
            [
                "Dvd/VIDEO_TS/VIDEO_TS.IFO",
                "Dvd/VIDEO_TS/VIDEO_TS.nfo",
                "Dvd/VIDEO_TS/VTS_01_1.VOB",
                "Dvd/Dvd-trailer.mkv",
                "Dvd/extras/Interview.mkv",
                "Flat Dvd/VIDEO_TS.IFO",
                "Flat Dvd/VTS_01_1.VOB",
                "Flat Dvd/movie.nfo",
                "Not A Dvd/VIDEO_TS/Movie.mkv"
            ]);

        Assert.Equal(
            [
                "Dvd/ < VIDEO_TS.nfo",
                "Dvd/Dvd-trailer.mkv",
                "Dvd/extras/Interview.mkv",
                "Flat Dvd/ < movie.nfo",
                "Not A Dvd/VIDEO_TS/Movie.mkv"
            ],
            found);
    }

    [Fact]
    public async Task ScanAsync_ExcludedFolder_IsNeverListed()
    {
        var fileSystem = CreateFileSystem(_root, ["Movie/Movie.mkv", "@eaDir/Junk.mkv", "Private/Secret.mkv", "Private/.ignore"]);
        fileSystem.MakeUnreadable(Path.Combine(_root, "@eaDir"));
        fileSystem.MakeUnreadable(Path.Combine(_root, "Private"));
        var context = ScanContextFactory.Create(fileSystem, _root);

        var files = await ScanAsync(fileSystem, context);

        Assert.Equal(Path.Combine(_root, "Movie", "Movie.mkv"), Assert.Single(files).Path);
        Assert.Empty(context.IncompletePaths);
    }

    [Fact]
    public async Task ScanAsync_UnreadableFolder_IsReportedAndSkipped()
    {
        var fileSystem = CreateFileSystem(_root, ["A/A.mkv", "B/B.mkv", "C/C.mkv"]);
        fileSystem.MakeUnreadable(Path.Combine(_root, "B"));
        var context = ScanContextFactory.Create(fileSystem, _root);

        var files = await ScanAsync(fileSystem, context);

        Assert.Equal(["A.mkv", "C.mkv"], files.Select(f => Path.GetFileName(f.Path)).Order());
        Assert.Equal([Path.Combine(_root, "B")], context.IncompletePaths);
    }

    [Fact]
    public async Task ScanAsync_VobSubIndex_IsSidecarOfTheVideo()
    {
        var fileSystem = CreateFileSystem(_root, ["Up/Up.mkv", "Up/Up.en.idx", "Up/Up.en.sub"]);
        var context = ScanContextFactory.Create(fileSystem, _root);

        var file = Assert.Single(await ScanAsync(fileSystem, context));

        Assert.Equal(["Up.en.idx", "Up.en.sub"], file.SidecarPaths.Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ScanAsync_AudioNamedAfterVideo_IsSidecarAndMediaFile()
    {
        var fileSystem = CreateFileSystem(_root, ["Up/Up.mkv", "Up/Up.es.mka", "Up/Theme.mka"]);
        var context = ScanContextFactory.Create(fileSystem, _root);

        var files = (await ScanAsync(fileSystem, context)).ToDictionary(f => Path.GetFileName(f.Path), f => f.SidecarPaths.Select(Path.GetFileName).ToList());

        Assert.Equal(["Theme.mka", "Up.es.mka", "Up.mkv"], files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["Up.es.mka"], files["Up.mkv"]);
        Assert.Empty(files["Up.es.mka"]);
    }

    // The probe looks for subtitles of videos and lyrics of songs, so an audio track must not take the subtitles of its video.
    [Theory]
    [InlineData("Up/Up.mkv", "Up/Up.es.srt")]
    [InlineData("Up/Up.mkv", "Up/Up.es.forced.srt")]
    [InlineData("Up/Up.mkv", "Up/Up.es.idx", "Up/Up.es.sub")]
    [InlineData("Up/Up.4k.mkv", "Up/Up.4k.es.srt")]
    [InlineData("Dvd", "Dvd/Dvd.es.srt")]
    [InlineData("Up/Up.es.mka", "Up/Up.es.lrc")]
    public async Task ScanAsync_SidecarNamedAfterAudioTrack_DependsOnItsKind(string owner, params string[] sidecars)
    {
        string[] media = ["Up/Up.mkv", "Up/Up.es.mka", "Up/Up.4k.mkv", "Up/Up.4k.es.mka", "Dvd/VIDEO_TS/VTS_01_1.VOB", "Dvd/Dvd.es.mka"];
        var fileSystem = CreateFileSystem(_root, media.Concat(sidecars));
        var context = ScanContextFactory.Create(fileSystem, _root);

        var files = await ScanAsync(fileSystem, context);

        Assert.All(sidecars, s => Assert.Equal([GetFullPath(owner)], files.Where(f => f.SidecarPaths.Contains(GetFullPath(s))).Select(f => f.Path)));

        string GetFullPath(string path) => Path.Combine(_root, path.Replace('/', Path.DirectorySeparatorChar));
    }

    // They have the extension of an audio file, but only point to one, so they are no track of the video.
    [Theory]
    [InlineData("Up.en.strm")]
    [InlineData("Up.cue")]
    [InlineData("Up.pls")]
    public async Task ScanAsync_PointerToAudioNamedAfterVideo_IsMediaFileOnly(string pointer)
    {
        var fileSystem = CreateFileSystem(_root, ["Up/Up.mkv", "Up/" + pointer]);
        var context = ScanContextFactory.Create(fileSystem, _root);

        var files = (await ScanAsync(fileSystem, context)).ToDictionary(f => Path.GetFileName(f.Path), f => f.SidecarPaths);

        Assert.Equal(new[] { "Up.mkv", pointer }.Order(StringComparer.Ordinal), files.Keys.Order(StringComparer.Ordinal));
        Assert.Empty(files["Up.mkv"]);
    }

    [Fact]
    public async Task ScanAsync_MissingRoot_IsReported()
    {
        var context = ScanContextFactory.Create(new InMemoryFileSystem(), _root);

        Assert.Empty(await ScanAsync(new InMemoryFileSystem(), context));
        Assert.Equal([_root], context.IncompletePaths);
    }

    [Fact]
    public async Task ScanAsync_FillsFileDetails()
    {
        var fileSystem = new InMemoryFileSystem();
        var path = Path.Combine(_root, "Up", "Up.mkv");
        fileSystem.AddFile(path, 4711);
        var context = ScanContextFactory.Create(fileSystem, _root);

        var file = Assert.Single(await ScanAsync(fileSystem, context));

        Assert.Equal(4711, file.Size);
        Assert.Equal(fileSystem.GetLastWriteTimeUtc(path), file.LastModifiedUtc);
        Assert.Equal(context.Root.LibraryId, file.LibraryId);
        Assert.False(file.IsDirectory);
        Assert.Empty(file.ContainerMetadataPaths);
    }

    [Fact]
    public async Task ScanAsync_ContainerMetadata_IsCarriedToFilesBelow()
    {
        var fileSystem = CreateFileSystem(
            _root,
            [
                "Show/tvshow.nfo",
                "Show/Season 1/season.nfo",
                "Show/Season 1/Show S01E01.mkv",
                "Show/Season 1/Show S01E01.nfo",
                "Show/Season 2/Show S02E01.mkv",
                "Other/Other.mkv",
                "tvshow.nfo"
            ]);

        var files = await ScanAsync(fileSystem, ScanContextFactory.Create(fileSystem, _root));

        Assert.Equal(
            [
                "Other.mkv:",
                "Show S01E01.mkv: Show/Season 1/season.nfo, Show/tvshow.nfo",
                "Show S02E01.mkv: Show/tvshow.nfo"
            ],
            files
                .Select(f => $"{Path.GetFileName(f.Path)}: {string.Join(", ", f.ContainerMetadataPaths.Select(p => Path.GetRelativePath(_root, p).Replace(Path.DirectorySeparatorChar, '/')))}".TrimEnd())
                .Order(StringComparer.Ordinal));
    }

    // The walk does not come through the folders above the one it starts in.
    [Theory]
    [InlineData("tvshow.nfo")]
    [InlineData("TVShow.nfo")]
    [InlineData("Season.nfo")]
    [InlineData("artist.NFO")]
    [InlineData("Album.nfo")]
    [InlineData("Collection.xml")]
    public async Task ScanAsync_StartPath_HasTheContainerMetadataOfTheWholeLibrary(string name)
    {
        var fileSystem = CreateFileSystem(_root, [$"A/{name}", $"A/B/{name}", "A/B/C/File.mkv", name]);
        var library = ScanContextFactory.Create(fileSystem, _root);
        var folder = new ScanContext(library.Request, library.Root with { StartPath = Path.Combine(_root, "A", "B", "C") }, library.Scope, new DirectoryService(fileSystem));

        var expected = Assert.Single(await ScanAsync(fileSystem, library)).ContainerMetadataPaths;
        Assert.Equal([Path.Combine(_root, "A", "B", name), Path.Combine(_root, "A", name)], expected);
        Assert.Equal(expected, Assert.Single(await ScanAsync(fileSystem, folder)).ContainerMetadataPaths);
    }

    [Fact]
    public async Task ScanAsync_LargeLibrary_ReadsFoldersOnDemand()
    {
        const int FolderCount = 1_000;
        const int FilesPerFolder = 100;
        var listedFolders = 0;
        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(f => f.GetDirectoryInfo(_root)).Returns(ScanContextFactory.Entry(_root, isDirectory: true));
        fileSystem.Setup(f => f.AreEqual(It.IsAny<string>(), It.IsAny<string>())).Returns((string a, string b) => a == b);
        fileSystem.Setup(f => f.GetFileSystemEntries(It.IsAny<string>(), false)).Returns((string path, bool _) =>
        {
            listedFolders++;
            return path == _root
                ? Enumerable.Range(0, FolderCount).Select(i => ScanContextFactory.Entry(Path.Combine(_root, $"Movie {i}"), isDirectory: true))
                : Enumerable.Range(0, FilesPerFolder).Select(i => ScanContextFactory.Entry(Path.Combine(path, $"{i}.mkv")));
        });

        var count = 0;
        await foreach (var file in CreateProvider(fileSystem.Object).ScanAsync(
            ScanContextFactory.Create(fileSystem.Object, _root).Root,
            ScanContextFactory.Create(fileSystem.Object, _root),
            TestContext.Current.CancellationToken))
        {
            // The root plus the folders of the files seen so far, and nothing ahead of that.
            Assert.Equal(1 + (count / FilesPerFolder) + 1, listedFolders);
            count++;
        }

        Assert.Equal(FolderCount * FilesPerFolder, count);
    }

    [Fact]
    public async Task ScanAsync_Cancelled_Stops()
    {
        var fileSystem = CreateFileSystem(_root, ["A/A.mkv", "B/B.mkv"]);
        var context = ScanContextFactory.Create(fileSystem, _root);
        using var cancellation = new CancellationTokenSource();
        var count = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var file in CreateProvider(fileSystem).ScanAsync(context.Root, context, cancellation.Token))
            {
                count++;
                await cancellation.CancelAsync();
            }
        });

        Assert.Equal(1, count);
    }

    private static InMemoryFileSystem CreateFileSystem(string root, IEnumerable<string> files)
    {
        var fileSystem = new InMemoryFileSystem();
        foreach (var file in files)
        {
            fileSystem.AddFile(Path.Combine(root, file.Replace('/', Path.DirectorySeparatorChar)));
        }

        return fileSystem;
    }

    private static FileSystemScanProvider CreateProvider(IFileSystem fileSystem)
    {
        var ignoreRules = new ScanIgnoreRuleSet(
            [
                new BuiltInPatternIgnoreRule(Mock.Of<IServerApplicationPaths>(p => p.RootFolderPath == "/server/root")),
                new DotIgnoreFileRule(fileSystem, _ => string.Empty)
            ],
            NullLogger<ScanIgnoreRuleSet>.Instance);

        var (namingOptions, subtitles) = (new NamingOptions(), new MultiFileSubtitles([new VobSub()]));
        return new FileSystemScanProvider(
            fileSystem,
            namingOptions,
            Mock.Of<IImageProcessor>(p => p.SupportedInputFormats == new[] { "jpg", "jpeg", "png" }),
            ignoreRules,
            subtitles,
            new ExternalFileExtensions(namingOptions, subtitles),
            NullLogger<FileSystemScanProvider>.Instance);
    }

    private static ValueTask<List<ScannedFile>> ScanAsync(InMemoryFileSystem fileSystem, ScanContext context)
        => CreateProvider(fileSystem)
            .ScanAsync(context.Root, context, TestContext.Current.CancellationToken)
            .ToListAsync(TestContext.Current.CancellationToken);

    private static async Task<IEnumerable<string>> ScanAsync(string root, CollectionType? collectionType, IEnumerable<string> files)
    {
        var fileSystem = CreateFileSystem(root, files);
        var context = ScanContextFactory.Create(fileSystem, root, collectionType);

        return (await ScanAsync(fileSystem, context)).Select(Format).Order(StringComparer.Ordinal);

        string Format(ScannedFile file)
        {
            var path = Path.GetRelativePath(root, file.Path).Replace(Path.DirectorySeparatorChar, '/') + (file.IsDirectory ? "/" : string.Empty);
            return file.SidecarPaths.Count == 0
                ? path
                : path + " < " + string.Join(", ", file.SidecarPaths.Select(Path.GetFileName));
        }
    }
}
