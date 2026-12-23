using System;
using System.IO;
using Jellyfin.Scanner.Identity;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Providers;
using Xunit;

namespace Jellyfin.Scanner.Tests.Identity;

public class FileComparerTests
{
    private static readonly DateTime _date = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly string _root = Path.Combine(FixtureLibrary.MemoryRoot, "media", "Shows");

    private readonly InMemoryFileSystem _fileSystem = new();
    private readonly FileComparer _files;

    public FileComparerTests()
    {
        _files = new FileComparer(_fileSystem);
    }

    [Theory]
    [InlineData(0, 1L, 1L, false)]
    [InlineData(1000, 1L, 1L, false)]
    [InlineData(-1000, 1L, 1L, false)]
    [InlineData(1001, 1L, 1L, true)]
    [InlineData(-1001, 1L, 1L, true)]
    [InlineData(0, 1L, 2L, true)]
    [InlineData(0, null, 2L, false)]
    [InlineData(0, 1L, null, false)]
    [InlineData(1001, null, null, true)]
    public void HasChanged_ComparesDateAndSize(int milliseconds, long? storedSize, long? foundSize, bool expected)
    {
        Assert.Equal(expected, _files.HasChanged(_date, storedSize, _date.AddMilliseconds(milliseconds), foundSize));
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    public void IsFolderGone_NeedsReadableRoot(bool isThere, bool hasOtherFile, bool expected)
    {
        var folder = Path.Combine(_root, "Show");
        if (isThere)
        {
            _fileSystem.AddFile(Path.Combine(folder, "Show S01E01.mkv"));
        }

        if (hasOtherFile)
        {
            _fileSystem.AddFile(Path.Combine(_root, "Other", "Other S01E01.mkv"));
        }

        Assert.Equal(expected, IsFolderGone(folder));

        // An empty folder is what is left of a drive that is not connected.
        _fileSystem.AddDirectory(_root);
        Assert.Equal(expected, IsFolderGone(folder));
    }

    [Fact]
    public void IsFolderGone_UnreadableRoot_IsNotGone()
    {
        _fileSystem.AddFile(Path.Combine(_root, "Other", "Other S01E01.mkv"));
        _fileSystem.MakeUnreadable(_root);

        Assert.False(IsFolderGone(Path.Combine(_root, "Show")));
    }

    [Fact]
    public void IsFolderGone_WithoutPathOrRoot_IsGone()
    {
        Assert.True(IsFolderGone(null));
        Assert.True(IsFolderGone(string.Empty));
        Assert.True(IsFolderGone(Path.Combine(FixtureLibrary.MemoryRoot, "former library", "Show")));
    }

    private bool IsFolderGone(string? path) => _files.IsFolderGone(path, [_root], new DirectoryService(_fileSystem));

    [Theory]
    [InlineData("Shows", true, false)]
    [InlineData("collections", true, true)]
    [InlineData("collections", false, false)]
    public void IsRootAccessible_EmptyFolder_IsOnlyFineForTheCollections(string name, bool exists, bool expected)
    {
        var path = Path.Combine(FixtureLibrary.MemoryRoot, "data", name);
        if (exists)
        {
            _fileSystem.AddDirectory(path);
        }

        Assert.Equal(expected, _files.IsRootAccessible(path, new DirectoryService(_fileSystem)));
    }
}
