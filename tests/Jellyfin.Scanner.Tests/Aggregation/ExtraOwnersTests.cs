using System;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Scanner.Aggregation;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Scanning;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Aggregation;

public class ExtraOwnersTests
{
    [Fact]
    public void ExtrasAndOwnersFoundAtTheSameTime_AreLinked()
    {
        var owners = new ExtraOwners();
        var scope = new Mock<FileScanScope>().Object;
        var movies = Enumerable.Range(0, 300).Select(i => new Movie { Id = Guid.NewGuid(), Path = $"/movies/{i}.mkv" }).ToList();
        var extras = movies.SelectMany(m => Enumerable.Range(0, 10).Select(_ => (Extra: new Trailer(), Owner: m))).ToList();

        // Half of the extras come before the owners, the other half together with them.
        var actions = extras.Select(e => (Action)(() => owners.SetOwner(e.Extra, e.Owner.Path, scope))).ToList();
        actions.InsertRange(actions.Count / 2, movies.Select(m => (Action)(() => owners.AddOwner(m.Path, m, [m], scope))));
        Parallel.ForEach(actions, a => a());

        Assert.All(extras, e => Assert.Equal(e.Owner.Id, e.Extra.OwnerId));
        Assert.All(movies, m => Assert.Equal([m], owners.GetCachedItems(m.Path, scope)));
        Assert.Empty(owners.GetCachedItems("/movies/unknown.mkv", scope));
    }
}
