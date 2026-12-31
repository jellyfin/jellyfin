using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Scanning.Model;
using Xunit;

namespace Jellyfin.Scanner.Tests.Persistence;

/// <summary>
/// Box sets that a folder defines, with or without media in it.
/// </summary>
/// <remarks>
/// The items that a <c>collection.xml</c> lists are read from the disk, so they are left out here.
/// </remarks>
[Collection(ServerHostTests.Name)]
public class BoxSetFolderTests
{
    private const string Marked = "Trilogy [boxset]/collection.xml";
    private const string Unmarked = "Heist Films/collection.xml";
    private const string Empty = "Empty [boxset]/poster.jpg";

    [Theory]
    [InlineData(CollectionType.boxsets)]
    [InlineData(CollectionType.movies)]
    public async Task FolderWithoutMedia_IsBoxSet(CollectionType collectionType)
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Box Sets", collectionType, string.Join('\n', Marked, Unmarked, Empty)));

        await host.ScanAsync();

        var boxSets = host.GetItems().OfType<BoxSet>().OrderBy(b => b.Name).ToList();
        Assert.Equal(["Empty", "Heist Films", "Trilogy"], boxSets.Select(b => b.Name));
        Assert.Equal(["Empty [boxset]", "Heist Films", "Trilogy [boxset]"], boxSets.Select(b => System.IO.Path.GetFileName(b.Path)));
        var root = ((CollectionFolder)host.LibraryManager.GetItemById(host.LibraryId)!).GetPhysicalFolders().Single();
        Assert.All(boxSets, b => Assert.Equal(root.Id, b.ParentId));
        Assert.Equal(3, host.LibraryManager.GetItemList(new InternalItemsQuery { AncestorIds = [host.LibraryId], IncludeItemTypes = [BaseItemKind.BoxSet] }).Count);
    }

    [Fact]
    public async Task UnchangedFolder_IsNotWrittenAgain()
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Box Sets", CollectionType.boxsets, Marked));
        await host.ScanAsync();
        var id = host.GetItems().OfType<BoxSet>().Single().Id;

        var results = await host.ScanAsync();

        Assert.Empty(results[0].Plan.Operations);
        Assert.Equal(id, host.GetItems().OfType<BoxSet>().Single().Id);
    }

    [Fact]
    public async Task ChangedCollectionXml_UpdatesTheBoxSet()
    {
        var library = new FixtureLibrary("Box Sets", CollectionType.boxsets, Marked);
        await using var host = await PersistenceHost.CreateAsync(library);
        await host.ScanAsync();
        var id = host.GetItems().OfType<BoxSet>().Single().Id;

        // What the file says now.
        library.SetMetadata("Trilogy [boxset]", i => i.Overview = "Changed");
        host.FileSystem.AddFile(host.GetPath(Marked), 2048, System.DateTime.UtcNow.AddMinutes(1));
        var results = await host.ScanAsync();

        var operation = Assert.Single(results[0].Plan.Operations);
        Assert.Equal((PersistenceOperationKind.Update, id), (operation.Kind, operation.ItemId));
        Assert.Equal("Changed", host.GetItems().OfType<BoxSet>().Single().Overview);
    }

    [Fact]
    public async Task DeletedFolder_RemovesTheBoxSet()
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Box Sets", CollectionType.boxsets, string.Join('\n', Marked, Unmarked)));
        await host.ScanAsync();

        host.Remove("Trilogy [boxset]");
        await host.ScanAsync();

        Assert.Equal("Heist Films", host.GetItems().OfType<BoxSet>().Single().Name);
    }

    [Fact]
    public async Task BoxSet_KeepsItsIdWhenMediaComesAndGoes()
    {
        const string Movie = "Trilogy [boxset]/Part One (2001)/Part One (2001).mkv";
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, Marked));
        await host.ScanAsync();
        var id = host.GetItems().OfType<BoxSet>().Single().Id;

        // With a movie in it, the folder is the container of the movie.
        host.AddFile(Movie);
        await host.ScanAsync();
        Assert.Equal(id, host.GetItems().OfType<BoxSet>().Single().Id);
        Assert.Equal(id, host.GetItem<Movie>(Movie).ParentId);

        host.Remove("Trilogy [boxset]/Part One (2001)");
        await host.ScanAsync();
        Assert.Equal(id, host.GetItems().OfType<BoxSet>().Single().Id);
        Assert.Empty(host.GetItems().OfType<Movie>());

        // And it is a known file again.
        var results = await host.ScanAsync();
        Assert.Empty(results[0].Plan.Operations);
    }

    [Fact]
    public async Task BoxSetFolder_WithMediaFurtherDown_IsOnlyTheContainer()
    {
        const string Movie = "Trilogy [boxset]/Discs/Part One (2001)/Part One (2001).mkv";
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, string.Join('\n', Marked, Movie)));

        await host.ScanAsync();

        var boxSet = host.GetItems().OfType<BoxSet>().Single();
        Assert.Equal(host.GetPath("Trilogy [boxset]"), boxSet.Path);
        Assert.Contains(host.GetItem<Movie>(Movie).ParentId, host.GetItems().OfType<Folder>().Where(f => f.ParentId.Equals(boxSet.Id)).Select(f => f.Id));
    }

    /// <summary>
    /// The library monitor only has the folder of the changed file scanned, without its subfolders.
    /// </summary>
    /// <param name="changed">The changed file.</param>
    /// <param name="movie">The movie in the box set.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData("Set [boxset]/collection.xml", "Set [boxset]/A (2000)/A (2000).mkv")]
    [InlineData("Set [boxset]/poster.jpg", "Set [boxset]/A (2000)/A (2000).mkv")]
    [InlineData("Set [boxset]/poster.jpg", "Set [boxset]/Discs/A (2000)/A (2000).mkv")]
    [InlineData("Set [boxset]/A (2000)/poster.jpg", "Set [boxset]/A (2000)/A (2000).mkv")]
    public async Task ChangedFileInTheFolder_LeavesOneBoxSet(string changed, string movie)
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, "Set [boxset]/collection.xml\n" + movie));
        await host.ScanAsync();
        var id = host.GetItems().OfType<BoxSet>().Single().Id;
        var parentId = host.GetItem<Movie>(movie).ParentId;

        host.FileSystem.AddFile(host.GetPath(changed), 2048, System.DateTime.UtcNow.AddMinutes(1));
        await host.ScanAsync(new ScanRequest { Mode = ScanMode.ScanPaths, RootPaths = [host.GetPath(changed)] });

        Assert.Equal(id, Assert.Single(host.GetItems().OfType<BoxSet>()).Id);
        Assert.Equal(parentId, host.GetItem<Movie>(movie).ParentId);
        Assert.Empty(host.Errors);
    }

    [Theory]
    [InlineData("Set [boxset]/A (2000)/A (2000).mkv", "Set [boxset]/A (2000)", ScanMode.ScanChanged)]
    [InlineData("Set [boxset]/A (2000)/A (2000).mkv", "Set [boxset]/A (2000)", ScanMode.ScanAll)]
    [InlineData("Set [boxset]/A (2000)/A (2000).mkv", "Set [boxset]/A (2000)", ScanMode.ScanPaths)]
    [InlineData("Set [boxset]/A (2000).mkv", "Set [boxset]/A (2000).mkv", ScanMode.ScanChanged)]
    [InlineData("Set [boxset]/A (2000).mkv", "Set [boxset]/A (2000).mkv", ScanMode.ScanPaths)]
    public async Task LastMovieDeleted_KeepsTheBoxSet(string movie, string deleted, ScanMode mode)
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, "B (2000)/B (2000).mkv\n" + movie));
        await host.ScanAsync();
        var id = host.GetItems().OfType<BoxSet>().Single().Id;

        host.Remove(deleted);
        await host.ScanAsync(new ScanRequest { Mode = mode, RootPaths = mode == ScanMode.ScanPaths ? [host.GetPath(deleted)] : [] });

        Assert.Equal(id, Assert.Single(host.GetItems().OfType<BoxSet>()).Id);
        Assert.Single(host.GetItems().OfType<Movie>());
        await host.ScanAsync();
        Assert.Equal(id, Assert.Single(host.GetItems().OfType<BoxSet>()).Id);

        host.Remove("Set [boxset]");
        await host.ScanAsync();
        Assert.Empty(host.GetItems().OfType<BoxSet>());
    }

    [Theory]
    [InlineData(CollectionType.movies, "Set [boxset]/A (2000).mkv")]
    [InlineData(null, "Set [boxset]/A (2000).mkv")]
    [InlineData(CollectionType.movies, "Set/collection.xml\nSet/A (2000).mkv")]
    [InlineData(CollectionType.movies, "Set [boxset]/A (2000).mkv\nSet [boxset]/A (2000)-trailer.mkv")]
    [InlineData(CollectionType.movies, "Set [boxset]/A (2000).mkv\nSet [boxset]/B (2001).mkv")]
    public async Task MovieDirectlyInTheFolder_IsInTheBoxSet(CollectionType? type, string files)
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Movies", type, files));

        await host.ScanAsync();

        var boxSet = Assert.Single(host.GetItems().OfType<BoxSet>());
        Assert.Equal("Set", boxSet.Name);
        var movie = host.GetItems().OfType<Movie>().OrderBy(m => m.Path).First();
        Assert.Equal(("A", 2000, boxSet.Id, true), (movie.Name, movie.ProductionYear, movie.ParentId, movie.IsInMixedFolder));
    }

    [Theory]
    [InlineData("One [boxset]/collection.xml\nTwo [boxset]/collection.xml", 1)]
    [InlineData("One [boxset]/collection.xml", 0)]
    public async Task DeletedCollection_IsRemoved(string files, int left)
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("collections", CollectionType.boxsets, files));
        await host.ScanAsync();
        Assert.Equal(left + 1, host.GetItems().OfType<BoxSet>().Count());

        host.Remove("One [boxset]");
        await host.ScanAsync();

        Assert.Equal(left, host.GetItems().OfType<BoxSet>().Count());
    }

    // An unmounted network share is an empty folder as well.
    [Fact]
    public async Task EmptyLibraryFolder_KeepsTheItems()
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, "One [boxset]/collection.xml"));
        await host.ScanAsync();

        host.Remove("One [boxset]");
        await host.ScanAsync();

        Assert.Single(host.GetItems().OfType<BoxSet>());
    }

    [Fact]
    public async Task CollectionMadeThroughTheApi_StaysAsItIs()
    {
        const string Movie = "A (2000)/A (2000).mkv";
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, Movie));
        await host.ScanAsync();

        // Like the collection manager: an empty folder, and the box set stored right away with what it lists.
        var path = host.GetPath("Trilogy [boxset]");
        host.FileSystem.AddDirectory(path);
        var boxSet = new BoxSet { Name = "Trilogy", Path = path, LinkedChildren = [LinkedChild.Create(host.GetItem<Movie>(Movie))] };
        ((CollectionFolder)host.LibraryManager.GetItemById(host.LibraryId)!).GetPhysicalFolders().Single().AddChild(boxSet);

        await host.ScanAsync();
        await host.ScanAsync();

        var stored = Assert.IsType<BoxSet>(Assert.Single(host.GetItems().OfType<BoxSet>()));
        Assert.Equal(boxSet.Id, stored.Id);
        Assert.Equal([host.GetItem<Movie>(Movie).Id], stored.GetLinkedChildren().Select(i => i.Id));
    }
}
