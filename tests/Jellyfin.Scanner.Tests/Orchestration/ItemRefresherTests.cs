using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Persistence;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Providers;
using Xunit;

namespace Jellyfin.Scanner.Tests.Orchestration;

/// <summary>
/// Refreshes of single items that do not go through a scan.
/// </summary>
[Collection(ServerHostTests.Name)]
public class ItemRefresherTests
{
    private const string Film = "Film (2000)/Film (2000).mkv";

    private readonly FixtureLibrary _library = new("Movies", CollectionType.movies, Film);

    [Fact]
    public async Task ChangedMetadata_IsStoredAndInTheInstance()
    {
        await using var host = await CreateAsync();
        var movie = host.LibraryManager.GetItemById(host.GetItem<Movie>(Film).Id)!;
        _library.SetMetadata(Film, i => i.Name = "Better Name");

        Assert.Equal(ItemUpdateType.None, await RefreshAsync(host, movie, MetadataRefreshMode.None));
        Assert.NotEqual(ItemUpdateType.None, await RefreshAsync(host, movie, MetadataRefreshMode.FullRefresh));

        Assert.Equal(("Better Name", "Better Name"), (movie.Name, host.GetItem<Movie>(Film).Name));
        Assert.Equal(["Updated " + Film], host.Events);
    }

    [Fact]
    public async Task FailingProvider_KeepsPeople()
    {
        _library.SetMetadata(Film, i => i.Name = "Film");
        _library.People[Film] = [new PersonInfo { Name = "Somebody", Type = PersonKind.Actor }];
        await using var host = await CreateAsync();
        var movie = host.GetItem<Movie>(Film);
        Assert.Single(host.LibraryManager.GetPeople(movie));
        _library.SetMetadata(Film, _ => throw new InvalidOperationException("Broken"));

        await RefreshAsync(host, movie, MetadataRefreshMode.FullRefresh, true);

        Assert.Single(host.LibraryManager.GetPeople(movie));
    }

    /// <summary>
    /// The folders around the media are what every query starts with.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task LibraryAndItsFolders_KeepTheirPlace()
    {
        await using var host = await CreateAsync();
        var library = (CollectionFolder)host.LibraryManager.GetItemById(host.LibraryId)!;
        var before = await CreateSnapshotAsync(host);
        var plans = host.Plans.Results.Count;

        foreach (var item in new[] { library, library.GetPhysicalFolders().Single(), host.LibraryManager.RootFolder, host.LibraryManager.GetUserRootFolder() })
        {
            await RefreshAsync(host, item, MetadataRefreshMode.Default, true);
        }

        Assert.Equal(plans + 4, host.Plans.Results.Count);

        // The library is newer than its folder, which therefore only finds out now that it is in it.
        Assert.Empty(before.Except(await CreateSnapshotAsync(host)));
        var added = Assert.Single((await CreateSnapshotAsync(host)).Except(before));
        Assert.StartsWith("AncestorIds | ParentItemId: CollectionFolder", added, StringComparison.Ordinal);
        Assert.Empty(host.Errors);
    }

    [Fact]
    public async Task ItemsWithoutFiles_CanBeRefreshed()
    {
        await using var host = await CreateAsync();
        BaseItem[] items =
        [
            new UserView { Id = Guid.NewGuid(), Name = "View", ViewType = CollectionType.movies },
            new LiveTvChannel { Id = Guid.NewGuid(), Name = "Channel", Number = "7" }
        ];
        foreach (var item in items)
        {
            host.LibraryManager.CreateItem(item, null);
            host.Plans.Clear();

            await RefreshAsync(host, item, MetadataRefreshMode.FullRefresh, true);

            Assert.True(Assert.Single(host.Plans.Results).Committed);
            Assert.Equal(item.Name, host.GetItems().Single(i => i.Id.Equals(item.Id)).Name);
        }

        Assert.Empty(host.Errors);
    }

    private static async Task<IReadOnlySet<string>> CreateSnapshotAsync(PersistenceHost host)
    {
        await using var context = host.CreateDbContext();
        return await DatabaseSnapshot.CreateAsync(context, host.Library);
    }

    private static Task<ItemUpdateType> RefreshAsync(PersistenceHost host, BaseItem item, MetadataRefreshMode mode, bool forceSave = false)
        => host.GetService<IProviderManager>().RefreshSingleItem(
            item,
            new MetadataRefreshOptions(new DirectoryService(host.FileSystem))
            {
                MetadataRefreshMode = mode,
                ImageRefreshMode = mode,
                ReplaceAllMetadata = mode == MetadataRefreshMode.FullRefresh,
                ForceSave = forceSave
            },
            TestContext.Current.CancellationToken);

    private async Task<PersistenceHost> CreateAsync()
    {
        var host = await PersistenceHost.CreateAsync(_library);
        await host.ScanAsync();
        host.Events.Clear();
        return host;
    }
}
