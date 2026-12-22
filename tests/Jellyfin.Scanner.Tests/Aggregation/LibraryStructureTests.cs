using System;
using System.Linq;
using Jellyfin.Scanner.Aggregation.Stored;
using Jellyfin.Scanner.Tests.FileScan;
using Jellyfin.Scanner.Tests.Identification;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using Xunit;

namespace Jellyfin.Scanner.Tests.Aggregation;

public class LibraryStructureTests
{
    [Fact]
    public void TargetedScan_OnlyLoadsTheFilesAroundIt()
    {
        using var host = new IdentificationHost(null, []);
        var folder = host.AddExisting<Folder>("A", "A");
        var movie = host.AddExisting<Movie>("A/a.mkv", "a");
        var trailer = host.AddExisting<Trailer>("Trailers/t.mkv", "t", t => t.OwnerId = movie.Id);
        var other = host.AddExisting<Movie>("B/b.mkv", "b");
        var structures = host.GetService<LibraryStructures>();
        var scopes = host.Library.KnownItems.Scopes;

        var structure = structures.Get(CreateContext("A"));
        Assert.Same(structure, structures.Get(CreateContext("A")));
        Assert.Equal([new FolderScope(host.GetFullPath("A"))], scopes);
        Assert.Equal((folder.Id, movie.Id, movie.Id), (structure.Find(folder.Id)?.ItemId, structure.Find(movie.Id)?.ItemId, structure.FindFile(movie.Path)?.ItemId));
        Assert.Equal((null, null), (structure.Find(other.Id), structure.FindFile(other.Path)));

        structure.LoadOwnedFiles([movie.Id]);
        Assert.Equal([trailer.Id], structure.GetOwnedFiles(movie.Id).Select(i => i.ItemId));

        // Another folder, and then everything. After that, there is nothing left to load.
        Assert.Same(structure, structures.Get(CreateContext("B")));
        Assert.Equal(other.Id, structure.FindFile(other.Path)?.ItemId);
        structures.Get(host.Context);
        structures.Get(CreateContext("C"));
        structure.LoadOwnedFiles([movie.Id]);
        Assert.Equal([new FolderScope(host.GetFullPath("A")), new FolderScope(host.GetFullPath("B")), null], scopes);
        Assert.Equal(trailer.Id, Assert.Single(structure.GetOwnedFiles(movie.Id)).ItemId);
        Assert.Equal(1, host.Library.KnownItems.Reads);

        ScanContext CreateContext(string start)
            => new(host.Context.Request, host.Context.Root with { StartPath = host.GetFullPath(start) }, host.Context.Scope, host.Context.DirectoryService);
    }
}
