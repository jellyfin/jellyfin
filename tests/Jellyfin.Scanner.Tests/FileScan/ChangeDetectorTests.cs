using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Naming.Common;
using Jellyfin.Scanner.FileScan;
using Jellyfin.Scanner.FileScan.Delta;
using Jellyfin.Scanner.FileScan.Subtitles;
using Jellyfin.Scanner.Identity;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Scanning;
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
    private readonly List<FolderScope?> _scopes = [];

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

        Assert.False(await NeedsRefreshAsync(WithSidecar("Up.mkv", sidecar)));
    }

    [Theory]
    [InlineData("Up.mkv", "Up.en.srt", true)]
    [InlineData("Up.mkv", "Up.srt", true)]
    [InlineData("Song.mp3", "Song.lrc", true)]

    // The media probe does not pick these up, so they would be reported by every scan
    [InlineData("Up.mkv", "Up-en.srt", false)]
    [InlineData("Up.mkv", "Up.txt", false)]
    [InlineData("Song.mp3", "Song.srt", false)]
    [InlineData("Up.dvd.disc", "Up.dvd.srt", false)]

    // They have the extension of an audio file, but only point to one
    [InlineData("Up.mkv", "Up.en.strm", false)]
    [InlineData("Up.mkv", "Up.strm", false)]
    [InlineData("Up.bin", "Up.cue", false)]
    [InlineData("Up.mkv", "Up.pls", false)]
    public async Task DetectAsync_UnknownExternalFile(string media, string sidecar, bool expected)
    {
        AddKnownFile(media);

        Assert.Equal(expected, await NeedsRefreshAsync(WithSidecar(media, sidecar)));
    }

    [Theory]
    [InlineData("Up.en.srt", "Up.en.srt")]
    public async Task DetectAsync_KnownExternalFile_IsUnchanged(string known, string found)
    {
        AddKnownFile("Up.mkv", externalFiles: [known]);

        Assert.False(await NeedsRefreshAsync(WithSidecar("Up.mkv", found)));
    }

    // What the server records of a VobSub pair (#17746): the .idx while both are there, the .sub alone without the .idx, and
    // nothing for an .idx without its .sub, which cannot be probed. The video itself does not change.
    [Theory]
    [InlineData("Up.en.idx", "Up.en.idx,Up.en.sub", false)]
    [InlineData("Up.en.idx", "Up.en.sub", true)]
    [InlineData("Up.en.idx", "Up.en.idx", true)]
    [InlineData("Up.en.idx", "", true)]
    [InlineData("Up.en.sub", "Up.en.sub", false)]
    [InlineData("Up.en.sub", "Up.en.idx,Up.en.sub", true)]
    [InlineData("", "Up.en.idx", false)]
    [InlineData("", "Up.en.idx,Up.en.sub", true)]
    public async Task DetectAsync_VobSubPair_ChangesWithEitherFile(string recorded, string present, bool expected)
    {
        AddKnownFile("Up.mkv", externalFiles: recorded.Length == 0 ? [] : [recorded]);
        var files = present.Split(',', StringSplitOptions.RemoveEmptyEntries);
        foreach (var file in files)
        {
            _fileSystem.AddFile(GetFullPath(file));
        }

        Assert.Equal(expected, await NeedsRefreshAsync(Found("Up.mkv") with { SidecarPaths = files.Select(GetFullPath).ToList() }));
    }

    // An audio file named after a video is a track of it. The video itself does not change.
    [Theory]
    [InlineData("", "Up.es.mka", true)]
    [InlineData("Up.es.mka", "Up.es.mka", false)]
    [InlineData("Up.es.mka", "", true)]
    [InlineData("Up.mka", "Up.mka", false)]
    [InlineData("", "Upside.mka", false)]
    public async Task DetectAsync_ExternalAudio_ChangesTheVideo(string recorded, string present, bool expected)
    {
        AddKnownFile("Up.mkv", externalFiles: recorded.Length == 0 ? [] : [recorded]);
        var files = present.Split(',', StringSplitOptions.RemoveEmptyEntries);
        foreach (var file in files)
        {
            _fileSystem.AddFile(GetFullPath(file));
        }

        Assert.Equal(expected, await NeedsRefreshAsync(Found("Up.mkv") with { SidecarPaths = files.Select(GetFullPath).ToList() }));
    }

    // The extension does not tell whether it is a song or a video, and it is not up to this stage. So it gets a look for everything that
    // can be a stream of either.
    [Theory]
    [InlineData("Up.strm", "Up.mp3", true)]
    [InlineData("Up.strm", "Up.en.srt", true)]
    [InlineData("Up.strm", "Up.lrc", true)]
    [InlineData("Up.strm", "Up.nfo", false)]
    [InlineData("Up.3gp", "Up.lrc", true)]
    public async Task DetectAsync_FileOfAnyKind_GetsALookForEveryKindOfStream(string media, string sidecar, bool expected)
    {
        AddKnownFile(media);

        Assert.Equal(expected, await NeedsRefreshAsync(WithSidecar(media, sidecar)));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task DetectAsync_KnownExternalFileNotFound_DependsOnWhetherItExists(bool exists, bool expected)
    {
        const string Subtitle = "../metadata/Up.en.srt";
        AddKnownFile("Up.mkv", externalFiles: [Subtitle]);
        _knownFiles[0] = _knownFiles[0] with { ExternalFilePaths = [Path.GetFullPath(GetFullPath(Subtitle))] };
        if (exists)
        {
            _fileSystem.AddFile(_knownFiles[0].ExternalFilePaths[0]);
        }

        Assert.Equal(expected, await NeedsRefreshAsync(Found("Up.mkv")));
    }

    /// <summary>
    /// A library can be large, and a scan often is about one folder in it. Also, a library with several roots is not read for each of them.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task OnlyTheScannedFolder_IsReadFromTheDatabase()
    {
        var context = ScanContextFactory.Create(_fileSystem, _root);
        var folder = new ScanContext(context.Request, context.Root with { StartPath = GetFullPath("Show"), IsRecursive = false }, context.Scope, context.DirectoryService);
        var folders = new OutdatedFolders(new KnownFileList([], _scopes), _fileSystem);

        await CreateDetector().DetectAsync(AsyncEnumerable.Empty<ScannedFile>(), context, TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken);
        await CreateDetector().DetectAsync(AsyncEnumerable.Empty<ScannedFile>(), folder, TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal([new FolderScope(_root), new FolderScope(GetFullPath("Show"), false)], _scopes);

        // Of a whole library, also those without a folder are looked at.
        _scopes.Clear();
        await folders.FindAsync(Guid.Empty, [context], TestContext.Current.CancellationToken);
        await folders.FindAsync(Guid.Empty, [folder], TestContext.Current.CancellationToken);
        Assert.Equal([null, new FolderScope(GetFullPath("Show"), false)], _scopes);
    }

    [Fact]
    public async Task DetectAsync_FullScan_ReportsKnownFilesAsChanged()
    {
        AddKnownFile("Same.mkv");
        AddKnownFile("Gone.mkv");

        var result = await DetectAsync(ScanMode.ScanAll, Found("Same.mkv"));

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
    {
        var (namingOptions, subtitles) = (new NamingOptions(), new MultiFileSubtitles([new VobSub()]));
        return new(new KnownFileList(_knownFiles, _scopes), _fileSystem, new FileComparer(_fileSystem), namingOptions, subtitles, new ExternalFileExtensions(namingOptions, subtitles), NullLogger<ChangeDetector>.Instance);
    }

    // Whatever is next to it, the file itself did not change.
    private async Task<bool> NeedsRefreshAsync(ScannedFile file)
    {
        var result = Assert.Single(await DetectFilesAsync(ScanMode.ScanChanged, file));
        Assert.Equal(FileChangeKind.Unchanged, result.ChangeKind);
        return result.NeedsRefresh;
    }

    private Task<List<(string Path, FileChangeKind Kind, Guid? ItemId)>> DetectAsync(params ScannedFile[] files)
        => DetectAsync(ScanMode.ScanChanged, files);

    private async Task<List<(string Path, FileChangeKind Kind, Guid? ItemId)>> DetectAsync(ScanMode mode, params ScannedFile[] files)
        => (await DetectFilesAsync(mode, files)).Select(f => (Path.GetRelativePath(_root, f.Path), f.ChangeKind, f.KnownItemId)).ToList();

    private async Task<List<ScannedFile>> DetectFilesAsync(ScanMode mode, params ScannedFile[] files)
        => await CreateDetector()
            .DetectAsync(files.ToAsyncEnumerable(), ScanContextFactory.Create(_fileSystem, _root, mode: mode), TestContext.Current.CancellationToken)
            .ToListAsync(TestContext.Current.CancellationToken);

    private sealed class KnownFileList(IReadOnlyList<KnownFile> files, List<FolderScope?> scopes) : IKnownFileIndex
    {
        public IAsyncEnumerable<KnownFile> GetKnownFilesAsync(Guid libraryId, FolderScope? scope, CancellationToken cancellationToken)
        {
            scopes.Add(scope);
            return files.ToAsyncEnumerable();
        }

        public Task<IReadOnlyList<KnownFolder>> GetKnownFoldersAsync(Guid libraryId, FolderScope? scope, CancellationToken cancellationToken)
        {
            scopes.Add(scope);
            return Task.FromResult<IReadOnlyList<KnownFolder>>([]);
        }
    }
}
