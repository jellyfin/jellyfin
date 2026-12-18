using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.FileScan.Delta;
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
    public async Task DetectAsync_DiscFolder_IgnoresSize()
    {
        AddKnownFile("Disc", size: 4_000_000_000);

        var result = await DetectAsync(Found("Disc", size: 0) with { IsDirectory = true });

        Assert.Equal(FileChangeKind.Unchanged, Assert.Single(result).Kind);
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

        _knownFiles.Add(new KnownFile(Guid.NewGuid(), Path.Combine(offlineRoot, "Movie.mkv"), Size, _modified, false));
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
        _knownFiles.Add(new KnownFile(Guid.NewGuid(), _root + " 2" + Path.DirectorySeparatorChar + "Movie.mkv", Size, _modified, false));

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

    private Guid AddKnownFile(string relativePath, long? size = Size, DateTime? modified = null)
    {
        var id = Guid.NewGuid();
        _knownFiles.Add(new KnownFile(id, GetFullPath(relativePath), size, modified ?? _modified, false));
        return id;
    }

    private ChangeDetector CreateDetector()
        => new(new KnownFileList(_knownFiles), _fileSystem, NullLogger<ChangeDetector>.Instance);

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
