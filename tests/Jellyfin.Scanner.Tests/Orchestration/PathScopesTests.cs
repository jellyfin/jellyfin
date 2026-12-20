using System;
using System.IO;
using System.Linq;
using Jellyfin.Scanner.Orchestration.Modes;
using Jellyfin.Scanner.Orchestration.Pipeline;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;
using Xunit;

namespace Jellyfin.Scanner.Tests.Orchestration;

public class PathScopesTests
{
    private static readonly string _root = Path.Combine(FixtureLibrary.MemoryRoot, "media", "Shows");

    /// <summary>
    /// Checks the folders that are scanned. A star stands for everything below a folder.
    /// </summary>
    /// <param name="paths">The changed paths.</param>
    /// <param name="expected">The folders.</param>
    [Theory]
    [InlineData("Show/Season 1", "Show/Season 1/*")]
    [InlineData("Show/Season 1/Show S01E01.mkv", "Show/Season 1")]
    [InlineData("Show/Season 1/Show S01E01.mkv|Show/Season 1/Show S01E01.nfo", "Show/Season 1")]
    [InlineData("Show/Season 1/Gone.mkv", "Show/Season 1/Gone.mkv/*|Show/Season 1")]
    [InlineData("Show/Gone/Deep/Gone.mkv", "Show/Gone/*|Show")]
    [InlineData("Show/Season 1|Show/Season 1/Show S01E01.mkv|Show", "Show/*")]
    [InlineData("Movie/VIDEO_TS/VIDEO_TS.IFO", "Movie/*")]
    [InlineData("Movie/BDMV", "Movie/*")]
    [InlineData("Loose.mkv", ".")]
    [InlineData("Gone", "Gone/*|.")]
    [InlineData("", "")]
    [InlineData("Show|", "")]
    [InlineData("../Other/Movie.mkv", null)]
    [InlineData("../Shows 2/Movie.mkv", null)]
    public void Limit_FindsTheSmallestScopes(string paths, string? expected)
    {
        var fileSystem = new InMemoryFileSystem();
        foreach (var file in new[] { "Show/Season 1/Show S01E01.mkv", "Show/Season 1/Show S01E01.nfo", "Movie/VIDEO_TS/VIDEO_TS.IFO", "Movie/BDMV/index.bdmv", "Loose.mkv" })
        {
            fileSystem.AddFile(Path.GetFullPath(Path.Combine(_root, file)));
        }

        var library = new ScanLibrary(Guid.NewGuid(), "Shows", [new LibraryScanRoot { LibraryId = Guid.NewGuid(), Path = _root, LibraryOptions = new LibraryOptions() }]);
        var limited = new PathScopes(fileSystem).Limit(library, paths.Split('|').Select(p => Path.GetFullPath(Path.Combine(_root, p))).ToList());

        Assert.All(limited.Roots, r => Assert.Equal((_root, library.Roots[0].LibraryId), (r.Path, r.LibraryId)));
        Assert.Equal(
            expected?.Split('|') ?? [],
            limited.Roots.Select(r => r.StartPath is null ? string.Empty : Path.GetRelativePath(_root, r.StartPath).Replace('\\', '/') + (r.IsRecursive ? "/*" : string.Empty)));
    }
}
