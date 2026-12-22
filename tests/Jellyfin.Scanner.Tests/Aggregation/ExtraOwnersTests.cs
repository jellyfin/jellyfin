using System;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Scanner.Aggregation;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.FileScan;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Aggregation;

public class ExtraOwnersTests
{
    [Fact]
    public void ExtrasAndOwnersFoundAtTheSameTime_AreLinked()
    {
        var owners = new ExtraOwners();
        var context = CreateContext(Mock.Of<FileScanScope>());
        var movies = Enumerable.Range(0, 300).Select(i => new Movie { Id = Guid.NewGuid(), Path = $"/movies/{i}.mkv" }).ToList();
        var extras = movies.SelectMany(m => Enumerable.Range(0, 10).Select(_ => (Extra: new Trailer(), Owner: m))).ToList();

        // Half of the extras come before the owners, the other half together with them.
        var actions = extras.Select(e => (Action)(() => owners.SetOwner(e.Extra, e.Owner.Path, context))).ToList();
        actions.InsertRange(actions.Count / 2, movies.Select(m => (Action)(() => owners.AddOwner(m.Path, m, [m], context))));
        Parallel.ForEach(actions, a => a());

        Assert.All(extras, e => Assert.Equal(e.Owner.Id, e.Extra.OwnerId));
        Assert.All(movies, m => Assert.Equal([m], owners.GetCachedItems(m.Path, context)));
        Assert.Empty(owners.GetCachedItems("/movies/unknown.mkv", context));
    }

    [Fact]
    public void ReleasedLibrary_LeavesTheOthers()
    {
        const string Path = "/movies/1.mkv";
        var owners = new ExtraOwners();
        var scope = Mock.Of<FileScanScope>();
        var (first, second, otherScan) = (CreateContext(scope), CreateContext(scope), CreateContext(Mock.Of<FileScanScope>()));
        foreach (var context in new[] { first, second, otherScan })
        {
            owners.AddOwner(Path, new Movie(), [new Movie()], context);
        }

        owners.Release(scope, first.Root.LibraryId);
        owners.Release(scope, otherScan.Root.LibraryId);

        Assert.Empty(owners.GetCachedItems(Path, first));
        Assert.Single(owners.GetCachedItems(Path, second));
        Assert.Single(owners.GetCachedItems(Path, otherScan));
    }

    private static ScanContext CreateContext(FileScanScope scope) => ScanContextFactory.Create(new InMemoryFileSystem(), "/movies", scope: scope);
}
