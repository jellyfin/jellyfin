using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Naming.Common;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.FileScan.Delta;
using Jellyfin.Scanner.FileScan.Subtitles;
using Jellyfin.Scanner.Identity;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Scanner.Tests.FileScan;

public class ChangeDetectorTests
{
    private const long Size = 1024;

    private static readonly DateTime _modified = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly string _root = Path.Combine(FixtureLibrary.MemoryRoot, "media", "Movies");

    private readonly InMemoryFileSystem _fileSystem = new();
    private readonly List<KnownFile> _knownFiles = [];

    public ChangeDetectorTests()
    {
        _fileSystem.AddFile(Path.Combine(_root, "Other.mkv"));
    }

    [Fact]
    public async Task DetectAsync_ClassifiesEveryKind()
    {
        var same = AddKnownFile("Same.mkv");
        var touched = AddKnownFile("Touched.mkv");
        var resized = AddKnownFile("Resized.mkv");
        var gone = AddKnownFile("Gone.mkv");

        var result = await DetectAsync(
            Found("Added.mkv"),
            Found("Same.mkv"),
            Found("Touched.mkv", modified: _modified.AddMinutes(1)),
            Found("Resized.mkv", size: Size + 1));

        Assert.Equal(
            [
                ("Added.mkv", FileChangeKind.New, null),
                ("Same.mkv", FileChangeKind.Unchanged, same),
                ("Touched.mkv", FileChangeKind.Changed, touched),
                ("Resized.mkv", FileChangeKind.Changed, resized),
                ("Gone.mkv", FileChangeKind.Removed, gone)
            ],
            result);
    }

    [Fact]
    public async Task DetectAsync_KeepsFileDetails()
    {
        AddKnownFile("Same.mkv");
        var found = Found("Same.mkv") with { SidecarPaths = ["Same.nfo"] };

        var file = Assert.Single(await CreateDetector().DetectAsync(new[] { found }.ToAsyncEnumerable(), ScanContextFactory.Create(_fileSystem, _root), TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken));

        Assert.Equal(found with { ChangeKind = FileChangeKind.Unchanged, KnownItemId = file.KnownItemId }, file);
    }

    [Fact]
    public async Task DetectAsync_Rename_IsRemovedAndNew()
    {
        AddKnownFile("Before.mkv");

        var result = await DetectAsync(Found("After.mkv"));

        Assert.Equal(
            [("After.mkv", FileChangeKind.New), ("Before.mkv", FileChangeKind.Removed)],
            result.Select(r => (r.Path, r.Kind)));
    }

    [Fact]
    public async Task DetectAsync_SubSecondDifferenceAndUnknownSize_AreUnchanged()
    {
        AddKnownFile("Rounded.mkv", modified: _modified.AddMilliseconds(900));
        AddKnownFile("NoSize.mkv", size: null);

        var result = await DetectAsync(Found("Rounded.mkv"), Found("NoSize.mkv"));

        Assert.All(result, r => Assert.Equal(FileChangeKind.Unchanged, r.Kind));
    }

    [Fact]
    public async Task DetectAsync_DiscFolder_IgnoresSizeAndDate()
    {
        AddKnownFile("Disc", size: 4_000_000_000);

        var result = await DetectAsync(Found("Disc", size: 0, modified: DateTime.MinValue) with { IsDirectory = true });

        Assert.Equal(FileChangeKind.Unchanged, Assert.Single(result).Kind);
    }

    [Theory]
    [InlineData("Up.nfo")]
    [InlineData("Up.jpg")]
    public async Task DetectAsync_MetadataSidecar_IsLeftToEnrichment(string sidecar)
    {
        AddKnownFile("Up.mkv");

        Assert.Equal(FileChangeKind.Unchanged, Assert.Single(await DetectAsync(WithSidecar("Up.mkv", sidecar))).Kind);
    }

    [Theory]
    [InlineData("Up.mkv", "Up.en.srt", FileChangeKind.Changed)]
    [InlineData("Up.mkv", "Up.srt", FileChangeKind.Changed)]
    [InlineData("Song.mp3", "Song.lrc", FileChangeKind.Changed)]

    // The media probe does not pick these up, so they would be reported by every scan
    [InlineData("Up.mkv", "Up-en.srt", FileChangeKind.Unchanged)]
    [InlineData("Up.mkv", "Up.txt", FileChangeKind.Unchanged)]
    [InlineData("Song.mp3", "Song.srt", FileChangeKind.Unchanged)]
    [InlineData("Up.dvd.disc", "Up.dvd.srt", FileChangeKind.Unchanged)]

    // They have the extension of an audio file, but only point to one
    [InlineData("Up.mkv", "Up.en.strm", FileChangeKind.Unchanged)]
    [InlineData("Up.mkv", "Up.strm", FileChangeKind.Unchanged)]
    [InlineData("Up.bin", "Up.cue", FileChangeKind.Unchanged)]
    [InlineData("Up.mkv", "Up.pls", FileChangeKind.Unchanged)]
    public async Task DetectAsync_UnknownExternalFile(string media, string sidecar, FileChangeKind expected)
    {
        AddKnownFile(media);

        var result = await DetectAsync(WithSidecar(media, sidecar));

        Assert.Equal(expected, Assert.Single(result).Kind);
    }

    [Theory]
    [InlineData("Up.en.srt", "Up.en.srt")]
    public async Task DetectAsync_KnownExternalFile_IsUnchanged(string known, string found)
    {
        AddKnownFile("Up.mkv", externalFiles: [known]);

        var result = await DetectAsync(WithSidecar("Up.mkv", found));

        Assert.Equal(FileChangeKind.Unchanged, Assert.Single(result).Kind);
    }

    // What the server records of a VobSub pair (#17746): the .idx while both are there, the .sub alone without the .idx, and
    // nothing for an .idx without its .sub, which cannot be probed. The video itself does not change.
    [Theory]
    [InlineData("Up.en.idx", "Up.en.idx,Up.en.sub", FileChangeKind.Unchanged)]
    [InlineData("Up.en.idx", "Up.en.sub", FileChangeKind.Changed)]
    [InlineData("Up.en.idx", "Up.en.idx", FileChangeKind.Changed)]
    [InlineData("Up.en.idx", "", FileChangeKind.Changed)]
    [InlineData("Up.en.sub", "Up.en.sub", FileChangeKind.Unchanged)]
    [InlineData("Up.en.sub", "Up.en.idx,Up.en.sub", FileChangeKind.Changed)]
    [InlineData("", "Up.en.idx", FileChangeKind.Unchanged)]
    [InlineData("", "Up.en.idx,Up.en.sub", FileChangeKind.Changed)]
    public async Task DetectAsync_VobSubPair_ChangesWithEitherFile(string recorded, string present, FileChangeKind expected)
    {
        AddKnownFile("Up.mkv", externalFiles: recorded.Length == 0 ? [] : [recorded]);
        var files = present.Split(',', StringSplitOptions.RemoveEmptyEntries);
        foreach (var file in files)
        {
            _fileSystem.AddFile(GetFullPath(file));
        }

        var result = await DetectAsync(Found("Up.mkv") with { SidecarPaths = files.Select(GetFullPath).ToList() });

        Assert.Equal(expected, Assert.Single(result).Kind);
    }

    // An audio file named after a video is a track of it. The video itself does not change.
    [Theory]
    [InlineData("", "Up.es.mka", FileChangeKind.Changed)]
    [InlineData("Up.es.mka", "Up.es.mka", FileChangeKind.Unchanged)]
    [InlineData("Up.es.mka", "", FileChangeKind.Changed)]
    [InlineData("Up.mka", "Up.mka", FileChangeKind.Unchanged)]
    [InlineData("", "Upside.mka", FileChangeKind.Unchanged)]
    public async Task DetectAsync_ExternalAudio_ChangesTheVideo(string recorded, string present, FileChangeKind expected)
    {
        AddKnownFile("Up.mkv", externalFiles: recorded.Length == 0 ? [] : [recorded]);
        var files = present.Split(',', StringSplitOptions.RemoveEmptyEntries);
        foreach (var file in files)
        {
            _fileSystem.AddFile(GetFullPath(file));
        }

        var result = await DetectAsync(Found("Up.mkv") with { SidecarPaths = files.Select(GetFullPath).ToList() });

        Assert.Equal(expected, Assert.Single(result).Kind);
    }

    // Only the library tells whether a .strm is a song or a video. The probe looks for the lyrics of a song and the tracks of a video.
    [Theory]
    [InlineData(CollectionType.music, "Up.mp3", FileChangeKind.Unchanged)]
    [InlineData(CollectionType.music, "Up.lrc", FileChangeKind.Changed)]
    [InlineData(CollectionType.books, "Up.mp3", FileChangeKind.Unchanged)]
    [InlineData(CollectionType.books, "Up.lrc", FileChangeKind.Changed)]
    [InlineData(CollectionType.movies, "Up.mp3", FileChangeKind.Changed)]
    [InlineData(CollectionType.movies, "Up.lrc", FileChangeKind.Unchanged)]
    public async Task DetectAsync_FileNextToStream_DependsOnTheLibrary(CollectionType collectionType, string sidecar, FileChangeKind expected)
    {
        AddKnownFile("Up.strm");

        var result = await CreateDetector()
            .DetectAsync(new[] { WithSidecar("Up.strm", sidecar) }.ToAsyncEnumerable(), ScanContextFactory.Create(_fileSystem, _root, collectionType), TestContext.Current.CancellationToken)
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(expected, Assert.Single(result).ChangeKind);
    }

    [Theory]
    [InlineData(true, FileChangeKind.Unchanged)]
    [InlineData(false, FileChangeKind.Changed)]
    public async Task DetectAsync_KnownExternalFileNotFound_DependsOnWhetherItExists(bool exists, FileChangeKind expected)
    {
        const string Subtitle = "../metadata/Up.en.srt";
        AddKnownFile("Up.mkv", externalFiles: [Subtitle]);
        _knownFiles[0] = _knownFiles[0] with { ExternalFilePaths = [Path.GetFullPath(GetFullPath(Subtitle))] };
        if (exists)
        {
            _fileSystem.AddFile(_knownFiles[0].ExternalFilePaths[0]);
        }

        Assert.Equal(expected, Assert.Single(await DetectAsync(Found("Up.mkv"))).Kind);
    }

    [Fact]
    public async Task DetectAsync_FullScan_ReportsKnownFilesAsChanged()
    {
        AddKnownFile("Same.mkv");
        AddKnownFile("Gone.mkv");

        var result = await DetectAsync(ScanMode.Full, Found("Same.mkv"));

        Assert.Equal([FileChangeKind.Changed, FileChangeKind.Removed], result.Select(r => r.Kind));
    }

    [Fact]
    public async Task DetectAsync_SameFileFromTwoProviders_IsNotNew()
    {
        AddKnownFile("Same.mkv");

        var result = await DetectAsync(Found("Same.mkv"), Found("Same.mkv"));

        Assert.Equal([FileChangeKind.Unchanged, FileChangeKind.Unchanged], result.Select(r => r.Kind));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DetectAsync_RootUnreachable_ReportsNothingAsRemoved(bool isEmptyMountPoint)
    {
        var offlineRoot = Path.Combine(FixtureLibrary.MemoryRoot, "offline");
        if (isEmptyMountPoint)
        {
            _fileSystem.AddDirectory(offlineRoot);
        }

        _knownFiles.Add(new KnownFile(Guid.NewGuid(), Path.Combine(offlineRoot, "Movie.mkv"), Size, _modified, []));
        var context = ScanContextFactory.Create(_fileSystem, offlineRoot);

        var result = await CreateDetector()
            .DetectAsync(AsyncEnumerable.Empty<ScannedFile>(), context, TestContext.Current.CancellationToken)
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Empty(result);
    }

    [Fact]
    public async Task DetectAsync_UnreadableFolder_KeepsItsFilesOnly()
    {
        AddKnownFile("Unreadable/Kept.mkv");
        AddKnownFile("Unreadable/Sub/Kept.mkv");
        AddKnownFile("Unreadable 2/Gone.mkv");
        var context = ScanContextFactory.Create(_fileSystem, _root);
        context.MarkIncomplete(Path.Combine(_root, "Unreadable"));

        var result = await CreateDetector()
            .DetectAsync(AsyncEnumerable.Empty<ScannedFile>(), context, TestContext.Current.CancellationToken)
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(GetFullPath("Unreadable 2/Gone.mkv"), Assert.Single(result).Path);
    }

    [Fact]
    public async Task DetectAsync_FilesOfOtherRoot_AreNotRemoved()
    {
        _knownFiles.Add(new KnownFile(Guid.NewGuid(), _root + " 2" + Path.DirectorySeparatorChar + "Movie.mkv", Size, _modified, []));

        Assert.Empty(await DetectAsync());
    }

    [Fact]
    public async Task DetectAsync_WalkFails_ReportsNothingAsRemoved()
    {
        AddKnownFile("Known.mkv");
        var result = new List<ScannedFile>();

        await Assert.ThrowsAsync<IOException>(async () =>
        {
            await foreach (var file in CreateDetector().DetectAsync(FailAfterOneFile(), ScanContextFactory.Create(_fileSystem, _root), TestContext.Current.CancellationToken))
            {
                result.Add(file);
            }
        });

        Assert.Equal(FileChangeKind.New, Assert.Single(result).ChangeKind);

        static async IAsyncEnumerable<ScannedFile> FailAfterOneFile()
        {
            yield return Found("First.mkv");
            await Task.Yield();
            throw new IOException();
        }
    }

    private static string GetFullPath(string relativePath)
        => Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));

    private static ScannedFile Found(string relativePath, long size = Size, DateTime? modified = null)
        => new()
        {
            Path = GetFullPath(relativePath),
            LibraryId = Guid.Empty,
            Size = size,
            LastModifiedUtc = modified ?? _modified
        };

    private static ScannedFile WithSidecar(string relativePath, string sidecar)
        => Found(relativePath) with { SidecarPaths = [GetFullPath(sidecar)] };

    private Guid AddKnownFile(string relativePath, long? size = Size, DateTime? modified = null, string[]? externalFiles = null)
    {
        var id = Guid.NewGuid();
        _knownFiles.Add(new KnownFile(id, GetFullPath(relativePath), size, modified ?? _modified, externalFiles?.Select(GetFullPath).ToArray() ?? [])
        {
            DateLastSavedUtc = DateTime.UtcNow,
            DateLastRefreshedUtc = DateTime.UtcNow
        });
        return id;
    }

    private ChangeDetector CreateDetector()
        => new(new KnownFileList(_knownFiles), _fileSystem, new FileComparer(_fileSystem), new NamingOptions(), new MultiFileSubtitles([new VobSub()]), NullLogger<ChangeDetector>.Instance);

    private Task<List<(string Path, FileChangeKind Kind, Guid? ItemId)>> DetectAsync(params ScannedFile[] files)
        => DetectAsync(ScanMode.Incremental, files);

    private async Task<List<(string Path, FileChangeKind Kind, Guid? ItemId)>> DetectAsync(ScanMode mode, params ScannedFile[] files)
        => await CreateDetector()
            .DetectAsync(files.ToAsyncEnumerable(), ScanContextFactory.Create(_fileSystem, _root, mode: mode), TestContext.Current.CancellationToken)
            .Select(f => (Path.GetRelativePath(_root, f.Path), f.ChangeKind, f.KnownItemId))
            .ToListAsync(TestContext.Current.CancellationToken);

    private sealed class KnownFileList(IReadOnlyList<KnownFile> files) : IKnownFileIndex
    {
        public IAsyncEnumerable<KnownFile> GetKnownFilesAsync(Guid libraryId, CancellationToken cancellationToken)
            => files.ToAsyncEnumerable();
    }
}
