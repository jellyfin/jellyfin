using System.IO;
using Jellyfin.Scanner.Aggregation.Containers;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Scanning.Model;
using Xunit;

namespace Jellyfin.Scanner.Tests.Aggregation;

public class ContainerPathsTests
{
    private static readonly string _show = Path.Combine(FixtureLibrary.MemoryRoot, "Show");

    [Fact]
    public void FindParent_TakesInnermostFolderAroundThePath()
    {
        var series = ContainerKey.FromPath(ContainerKind.Series, _show);
        var season = ContainerKey.FromPath(ContainerKind.Season, Path.Combine(_show, "Season 1"));

        Assert.Equal(season, ContainerPaths.FindParent(Path.Combine(_show, "Season 1", "01.mkv"), [series, season]));
        Assert.Equal(series, ContainerPaths.FindParent(Path.Combine(_show, "Season 1 - 01.mkv"), [series, season]));
        Assert.Equal(series, ContainerPaths.FindParent(season.Path, [series, season]));
        Assert.Null(ContainerPaths.FindParent(series.Path, [series, season]));
        Assert.Null(ContainerPaths.FindParent(null, [series, season]));
    }
}
