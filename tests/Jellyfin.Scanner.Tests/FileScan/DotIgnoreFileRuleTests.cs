using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Scanner.FileScan.Ignore;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Scanning;
using Xunit;

namespace Jellyfin.Scanner.Tests.FileScan;

public class DotIgnoreFileRuleTests
{
    private static readonly string _parent = Path.Combine(FixtureLibrary.MemoryRoot, "media");
    private static readonly string _root = Path.Combine(_parent, "Movies");

    private readonly InMemoryFileSystem _fileSystem = new();
    private readonly Dictionary<string, string> _contents = [];
    private readonly List<string> _reads = [];
    private readonly DotIgnoreFileRule _rule;

    public DotIgnoreFileRuleTests()
    {
        _fileSystem.AddDirectory(_root);
        _rule = new DotIgnoreFileRule(_fileSystem, path =>
        {
            _reads.Add(path);
            return _contents[path];
        });
    }

    public static TheoryData<string, string, bool, bool> PatternData => new()
    {
        { "SPs", "f:/cd/sps/ffffff.mkv", false, true },
        { "SPs", "cd/sps/ffffff.mkv", false, true },
        { "SPs", "/cd/sps/ffffff.mkv", false, true },
        { "SPs", @"C:\cd\sps\ffffff.mkv", true, true },
        { "SPs", @"D:\media\sps\movie.mkv", true, true },
        { "SPs", @"\\server\share\sps\file.mkv", true, true },

        // A backslash is an ordinary character in file names on other systems
        { "SPs", @"C:\cd\sps\ffffff.mkv", false, false },
        { "SPs", @"D:\media\sps\movie.mkv", false, false },

        // Negated pattern
        { "SPs\n!thebestshot.mkv", "f:/cd/sps/ffffff.mkv", false, true },
        { "SPs\n!thebestshot.mkv", "cd/sps/ffffff.mkv", false, true },
        { "SPs\n!thebestshot.mkv", "/cd/sps/ffffff.mkv", false, true },
        { "SPs\n!thebestshot.mkv", "f:/cd/sps/thebestshot.mkv", false, false },
        { "SPs\n!thebestshot.mkv", "cd/sps/thebestshot.mkv", false, false },
        { "SPs\n!thebestshot.mkv", "/cd/sps/thebestshot.mkv", false, false },
        { "SPs\n!thebestshot.mkv", @"C:\cd\sps\thebestshot.mkv", true, false },

        // Invalid patterns are skipped, valid ones still apply
        { MixedPatterns, "test.txt", false, true },
        { MixedPatterns, "videos/movie.mp4", false, true },
        { MixedPatterns, "movie.mkv", false, true },
        { MixedPatterns, "test.mp3", false, false },
        { MixedPatterns, @"C:\videos\movie.mp4", true, true },
        { MixedPatterns, @"D:\documents\test.txt", true, true },
        { MixedPatterns, @"E:\music\song.mp3", true, false },

        // Nothing valid in the file means that everything is excluded
        { InvalidPatterns, "any-file.txt", false, true },
        { InvalidPatterns, "any/path/to/file.mkv", false, true },
        { string.Empty, "any-file.txt", false, true },
        { "   \n\t\n   ", "any-file.txt", false, true }
    };

    private static string InvalidPatterns => "{\\colortbl;\\red255\\green255\\blue255;}\n\\invalid\\escape\\sequence";

    private static string MixedPatterns => "*.txt\n" + InvalidPatterns + "\nvideos/\r\n*.mkv";

    [Theory]
    [MemberData(nameof(PatternData))]
    public void IgnoreFile_IsIgnored(string content, string path, bool usesBackslashes, bool expected)
        => Assert.Equal(expected, IgnoreFile.Parse(".ignore", content).IsIgnored(path, isDirectory: false, usesBackslashes));

    [Fact]
    public void ShouldIgnore_NoIgnoreFile_ExcludesNothing()
        => Assert.False(ShouldIgnore("Up/Up.mkv"));

    [Fact]
    public void ShouldIgnore_EmptyFile_ExcludesFolderAndContent()
    {
        AddIgnoreFile(Path.Combine(_root, "Up"), string.Empty);

        Assert.True(ShouldIgnore("Up", isDirectory: true));
        Assert.True(ShouldIgnore("Up/Up.mkv"));
        Assert.False(ShouldIgnore("Cars/Cars.mkv"));
    }

    [Fact]
    public void ShouldIgnore_FileInParentFolder_Applies()
    {
        AddIgnoreFile(_root, "*.tmp");

        Assert.True(ShouldIgnore("Up/extras/a.tmp"));
        Assert.False(ShouldIgnore("Up/extras/a.mkv"));
    }

    [Fact]
    public void ShouldIgnore_ClosestFileWins()
    {
        AddIgnoreFile(_root, "*.mkv");
        AddIgnoreFile(Path.Combine(_root, "Up"), "*.tmp");

        Assert.False(ShouldIgnore("Up/Up.mkv"));
        Assert.True(ShouldIgnore("Cars/Cars.mkv"));
    }

    [Fact]
    public void ShouldIgnore_PatternWithTrailingSlash_MatchesFolderOnly()
    {
        AddIgnoreFile(_root, "videos/");

        Assert.True(ShouldIgnore("videos", isDirectory: true));
        Assert.False(ShouldIgnore("videos"));
    }

    [Fact]
    public void ShouldIgnore_FileAboveLibrary_IsNotConsulted()
    {
        AddIgnoreFile(_parent, string.Empty);

        Assert.False(ShouldIgnore("Up/Up.mkv"));
        Assert.Empty(_reads);
    }

    [Fact]
    public void ShouldIgnore_NestedLibraryRoots_StopsAtOutermost()
    {
        AddIgnoreFile(_parent, "*.mkv");
        AddIgnoreFile(FixtureLibrary.MemoryRoot, string.Empty);
        var context = ScanContextFactory.Create(_fileSystem, _root, libraryPaths: [_root, _parent]);

        Assert.True(ShouldIgnore("Up/Up.mkv", context: context));
        Assert.False(ShouldIgnore("Up/Up.mp4", context: context));
    }

    [Fact]
    public void ShouldIgnore_ScanOfSubfolder_AppliesFileInLibraryRoot()
    {
        AddIgnoreFile(_root, "*.mkv");
        var context = ScanContextFactory.Create(_fileSystem, Path.Combine(_root, "Up"), libraryPaths: [_root]);

        Assert.True(ShouldIgnore("Up/Up.mkv", context: context));
    }

    [Fact]
    public void ShouldIgnore_SameScan_ReadsFileOnce()
    {
        AddIgnoreFile(_root, "*.tmp");
        var context = ScanContextFactory.Create(_fileSystem, _root);

        Assert.True(ShouldIgnore("Up/a.tmp", context: context));
        Assert.True(ShouldIgnore("Up/extras/b.tmp", context: context));
        Assert.False(ShouldIgnore("Cars/Cars.mkv", context: context));

        Assert.Single(_reads);
    }

    [Fact]
    public void ShouldIgnore_NextScan_SeesChangedFile()
    {
        AddIgnoreFile(_root, "*.tmp");
        Assert.True(ShouldIgnore("a.tmp"));

        AddIgnoreFile(_root, "*.txt");

        Assert.False(ShouldIgnore("a.tmp"));
        Assert.True(ShouldIgnore("a.txt"));
    }

    [Fact]
    public void ShouldIgnore_UnreadableFile_Throws()
    {
        _fileSystem.AddFile(Path.Combine(_root, ".ignore"));
        var rule = new DotIgnoreFileRule(_fileSystem, _ => throw new IOException());

        Assert.Throws<IOException>(() => rule.ShouldIgnore(
            ScanContextFactory.Entry(Path.Combine(_root, "Up.mkv")),
            ScanContextFactory.Create(_fileSystem, _root)));
    }

    [Fact]
    public void ShouldIgnore_ConcurrentCalls_AgreeOnResult()
    {
        _fileSystem.AddFile(Path.Combine(_root, ".ignore"));
        var rule = new DotIgnoreFileRule(_fileSystem, _ => "*.tmp");
        var context = ScanContextFactory.Create(_fileSystem, _root);

        Parallel.For(0, 200, i =>
        {
            var extension = i % 2 == 0 ? "tmp" : "txt";
            var entry = ScanContextFactory.Entry(Path.Combine(_root, $"folder{i % 10}", $"{i}.{extension}"));
            Assert.Equal(i % 2 == 0, rule.ShouldIgnore(entry, context));
        });
    }

    [Fact]
    public void GetLibraryExclusions_ReturnsPatternsOfRoot()
    {
        AddIgnoreFile(_root, "*.tmp\n# comment\nextras/");

        var exclusion = Assert.Single(_rule.GetLibraryExclusions(ScanContextFactory.Create(_fileSystem, _root).Root));

        Assert.Equal(Path.Combine(_root, ".ignore"), exclusion.SourcePath);
        Assert.Equal(["*.tmp", "extras/"], exclusion.Patterns.Where(p => !p.StartsWith('#', StringComparison.Ordinal)));
        Assert.False(exclusion.ExcludesEverything);
    }

    [Fact]
    public void GetLibraryExclusions_EmptyFile_ExcludesEverything()
    {
        AddIgnoreFile(_root, string.Empty);

        Assert.True(Assert.Single(_rule.GetLibraryExclusions(ScanContextFactory.Create(_fileSystem, _root).Root)).ExcludesEverything);
    }

    [Fact]
    public void GetLibraryExclusions_NoFile_ReturnsNothing()
        => Assert.Empty(_rule.GetLibraryExclusions(ScanContextFactory.Create(_fileSystem, _root).Root));

    private void AddIgnoreFile(string directory, string content)
    {
        var path = Path.Combine(directory, ".ignore");
        _fileSystem.AddFile(path, content.Length);
        _contents[path] = content;
    }

    private bool ShouldIgnore(string relativePath, bool isDirectory = false, ScanContext? context = null)
        => _rule.ShouldIgnore(
            ScanContextFactory.Entry(Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar)), isDirectory),
            context ?? ScanContextFactory.Create(_fileSystem, _root));
}
