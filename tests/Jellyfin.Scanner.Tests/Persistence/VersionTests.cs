using System;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Scanner.Tests.Persistence;

[Collection(LegacyScannerTests.Name)]
public class VersionTests
{
    private const string First = "Dune (1984)/Dune (1984) - A.mkv";
    private const string Second = "Dune (1984)/Dune (1984) - B.mkv";
    private const string Third = "Dune (1984)/Dune (1984) - C.mkv";

    [Fact]
    public async Task Versions_AreItemsOfTheirOwn()
    {
        await using var host = await CreateAsync(First, Second);

        var primary = host.GetItem<Movie>(First);
        var version = host.GetItem<Movie>(Second);
        Assert.Equal([version.Path], primary.LocalAlternateVersions);
        Assert.Equal((primary.Id, primary.Id, primary.ParentId), (version.OwnerId, version.PrimaryVersionId, version.ParentId));
        Assert.Equal((primary.Name, primary.PresentationUniqueKey, 1001L), (version.Name, version.PresentationUniqueKey, version.Size));
        Assert.Equal([version.Id], host.LibraryManager.GetLocalAlternateVersionIds(primary));
    }

    [Fact]
    public async Task Parts_AreVideosWithTheIdTheServerExpects()
    {
        await using var host = await CreateAsync("Kill Bill (2003)/Kill Bill (2003)-cd1.avi", "Kill Bill (2003)/Kill Bill (2003)-cd2.avi");

        var primary = host.GetItem<Movie>("Kill Bill (2003)/Kill Bill (2003)-cd1.avi");
        var part = host.GetItem<Video>("Kill Bill (2003)/Kill Bill (2003)-cd2.avi");
        Assert.Equal((primary.Id, null), (part.OwnerId, part.PrimaryVersionId));
        Assert.Equal([part.Id], primary.GetAdditionalPartIds());
    }

    [Fact]
    public async Task RemovedVersion_LeavesPrimary()
    {
        await using var host = await CreateAsync(First, Second, Third);
        var primary = host.GetItem<Movie>(First);
        AddToCollection(host, host.GetItem<Movie>(Second));

        host.Remove(Second);
        await host.ScanAsync();

        Assert.Equal([primary.Id, host.GetItem<Movie>(Third).Id], GetMovies(host).Select(m => m.Id));
        Assert.Equal([host.GetPath(Third)], host.GetItem<Movie>(First).LocalAlternateVersions);
        Assert.Equal(primary.Id, GetCollectedId(host));
    }

    [Fact]
    public async Task RemovedPart_LeavesPrimary()
    {
        await using var host = await CreateAsync("Kill Bill (2003)/Kill Bill (2003)-cd1.avi", "Kill Bill (2003)/Kill Bill (2003)-cd2.avi");

        host.Remove("Kill Bill (2003)/Kill Bill (2003)-cd2.avi");
        await host.ScanAsync();

        Assert.Empty(Assert.IsType<Movie>(Assert.Single(host.GetItems())).AdditionalParts);
    }

    [Fact]
    public async Task RemovedPrimary_IsReplacedByVersion()
    {
        await using var host = await CreateAsync(First, Second, Third, "Dune (1984)/Dune (1984)-trailer.mkv");
        var ids = GetMovies(host).Select(m => m.Id).ToList();
        AddToCollection(host, host.GetItem<Movie>(First));

        host.Remove(First);
        await host.ScanAsync();

        var primary = host.GetItem<Movie>(Second);
        var version = host.GetItem<Movie>(Third);
        Assert.Equal(ids.Skip(1), GetMovies(host).Select(m => m.Id));
        Assert.Equal((null, Guid.Empty), (primary.PrimaryVersionId, primary.OwnerId));
        Assert.Equal([version.Path], primary.LocalAlternateVersions);
        Assert.Equal((primary.Id, primary.Id, primary.PresentationUniqueKey), (version.PrimaryVersionId, version.OwnerId, version.PresentationUniqueKey));
        Assert.Equal(primary.Id, Assert.Single(host.GetItems().OfType<Trailer>()).OwnerId);
        Assert.Equal(primary.Id, GetCollectedId(host));
    }

    [Fact]
    public async Task MovieThatBecomesVersion_GivesEverythingToNewPrimary()
    {
        await using var host = await CreateAsync(Second, "Dune (1984)/Dune (1984)-trailer.mkv");
        var before = host.GetItem<Movie>(Second);
        AddToCollection(host, before);
        await host.SetPlayedAsync(before);

        host.AddFile(First, 4711);
        await host.ScanAsync();

        var primary = host.GetItem<Movie>(First);
        var version = host.GetItem<Movie>(Second);
        Assert.Equal((before.Id, primary.Id, primary.Id), (version.Id, version.PrimaryVersionId, version.OwnerId));
        Assert.Null(primary.PrimaryVersionId);
        Assert.Equal(primary.Id, Assert.Single(host.GetItems().OfType<Trailer>()).OwnerId);
        Assert.Equal(primary.Id, GetCollectedId(host));
        Assert.True(host.IsPlayed(primary));
        Assert.True(host.IsPlayed(version));
    }

    [Fact]
    public async Task MovedVersions_KeepTheirIds()
    {
        await using var host = await CreateAsync(First, Second);
        var ids = GetMovies(host).Select(m => m.Id).ToList();

        host.Move("Dune (1984)", "Scifi/Dune (1984)");
        await host.ScanAsync();

        Assert.Equal(ids, GetMovies(host).Select(m => m.Id));
        var primary = host.GetItem<Movie>("Scifi/" + First);
        Assert.Equal([host.GetPath("Scifi/" + Second)], primary.LocalAlternateVersions);
        Assert.Equal(primary.Id, host.GetItem<Movie>("Scifi/" + Second).PrimaryVersionId);
        Assert.Single(await host.ScanAsync(), r => r.Plan.IsEmpty);
    }

    [Fact]
    public async Task LinkedVersions_SurviveMoveAndRemovalOfPrimary()
    {
        const string Other = "Dune Extended (1984)/Dune Extended (1984).mkv";
        await using var host = await CreateAsync(First, Other);
        var primary = host.GetItem<Movie>(First);
        var linked = host.GetItem<Movie>(Other);
        linked.SetPrimaryVersionId(primary.Id);
        primary.LinkedAlternateVersions = [new LinkedChild { ItemId = linked.Id, Type = LinkedChildType.LinkedAlternateVersion }];
        host.Save(linked, primary);

        host.Move("Dune (1984)", "Scifi/Dune (1984)");
        await host.ScanAsync();
        Assert.Equal(linked.Id, Assert.Single(host.GetItem<Movie>("Scifi/" + First).LinkedAlternateVersions).ItemId);

        host.Remove("Scifi");
        await host.ScanAsync();
        Assert.Null(host.GetItem<Movie>(Other).PrimaryVersionId);
    }

    [Fact]
    public async Task ChangedVersion_IsReadAgain()
    {
        await using var host = await CreateAsync(First, Second);
        host.AddFile(First, 1);
        host.AddFile(Second, 2);

        var result = (await host.ScanAsync())[0];

        var version = result.Plan.Operations.Single(o => o.Item!.Path == host.GetPath(Second));
        Assert.Equal((PersistenceOperationKind.Update, true, true, 2L), (version.Kind, version.Source!.WasProbed, version.Source.WasFileModified, version.Item!.Size));
    }

    private static Movie[] GetMovies(PersistenceHost host) => host.GetItems().OfType<Movie>().OrderBy(m => m.Path, StringComparer.Ordinal).ToArray();

    private static void AddToCollection(PersistenceHost host, BaseItem item)
        => host.Save(new BoxSet { Id = Guid.NewGuid(), Name = "List", LinkedChildren = [new LinkedChild { ItemId = item.Id, Type = LinkedChildType.Manual }] });

    private static Guid? GetCollectedId(PersistenceHost host) => Assert.Single(host.GetItems().OfType<BoxSet>().Single().LinkedChildren).ItemId;

    private static async Task<PersistenceHost> CreateAsync(params string[] files)
    {
        var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, string.Join('\n', files)));
        for (var i = 0; i < files.Length; i++)
        {
            host.AddFile(files[i], 1000 + i);
        }

        await host.ScanAsync();
        return host;
    }
}
