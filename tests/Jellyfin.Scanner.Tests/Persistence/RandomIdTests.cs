using System;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Identity;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Scanner.Tests.Persistence;

/// <summary>
/// Scans with IDs that cannot be worked out from a path, so that nothing can depend on that.
/// </summary>
[Collection(ServerHostTests.Name)]
public class RandomIdTests
{
    private static readonly string[] _movies =
    [
        "Alien (1979)/Alien (1979) - 1080p.mkv",
        "Alien (1979)/Alien (1979) - 2160p.mkv",
        "Alien (1979)/trailers/Teaser.mkv",
        "Long (2000)/Long (2000) part1.mkv",
        "Long (2000)/Long (2000) part2.mkv"
    ];

    [Theory]
    [InlineData(ScanMode.ScanChanged)]
    [InlineData(ScanMode.ScanAll)]
    public async Task Rescan_ChangesNothing(ScanMode mode)
    {
        await using var host = await CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, string.Join('\n', _movies)));
        var before = host.GetItems().Select(i => (i.Id, i.Path, i.OwnerId, i.ParentId)).Order().ToList();

        var result = (await host.ScanAsync(mode))[0];

        Assert.Empty(result.Plan.Operations);
        Assert.Equal(before, host.GetItems().Select(i => (i.Id, i.Path, i.OwnerId, i.ParentId)).Order());
    }

    [Fact]
    public async Task MovedMovie_KeepsIdsOfVersionsAndExtras()
    {
        await using var host = await CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, string.Join('\n', _movies)));
        var before = host.GetItems().Where(i => i.Path.Contains("Alien", StringComparison.Ordinal)).Select(i => i.Id).Order().ToList();
        await host.SetPlayedAsync(host.GetItem<Movie>(_movies[0]));

        host.Move("Alien (1979)", "Scifi/Alien (1979)");
        await host.ScanAsync();

        var after = host.GetItems().Where(i => i.Path.Contains("Alien", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, after.Count);
        Assert.Equal(before, after.Select(i => i.Id).Order());
        Assert.True(host.IsPlayed(host.GetItem<Movie>("Scifi/" + _movies[0])));
        Assert.Empty((await host.ScanAsync())[0].Plan.Operations);
    }

    [Fact]
    public async Task Parts_AreFoundByTheServer()
    {
        await using var host = await CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, string.Join('\n', _movies)));

        var part = Assert.Single(host.GetItem<Movie>(_movies[3]).GetAdditionalPartIds());

        Assert.Equal(host.GetPath(_movies[4]), host.LibraryManager.GetItemById(part)?.Path);
    }

    [Fact]
    public async Task ChangedAndMovedSeries_KeepsIds()
    {
        await using var host = await CreateAsync(new FixtureLibrary("Tv", CollectionType.tvshows, "Show/Season 1/Show S01E01.mkv\nShow/Season 1/Show S01E02.mkv"));
        var before = host.GetItems().Select(i => i.Id).Order().ToList();

        host.AddFile("Show/Season 1/Show S01E01.mkv", 5555);
        await host.ScanAsync();
        host.Move("Show", "The Show");
        host.AddFile("The Show/Season 1/Show S01E03.mkv", 3333);
        await host.ScanAsync();

        Assert.Subset(host.GetItems().Select(i => i.Id).ToHashSet(), before.ToHashSet());
        Assert.Equal((1, 1, 3), (host.GetItems().OfType<Series>().Count(), host.GetItems().OfType<Season>().Count(), host.GetItems().OfType<Episode>().Count()));
        Assert.All(host.GetItems().OfType<Episode>(), e => Assert.Equal((host.GetItems().OfType<Series>().Single().Id, host.GetItems().OfType<Season>().Single().Id), (e.SeriesId, e.SeasonId)));
    }

    private static async Task<PersistenceHost> CreateAsync(FixtureLibrary library)
    {
        var host = await PersistenceHost.CreateAsync(library, s => s.AddSingleton<IItemIdGenerator, RandomIdGenerator>());
        await host.ScanAsync();
        var movie = host.GetItems().First(i => !i.IsFolder && i.OwnerId.Equals(Guid.Empty));
        Assert.NotEqual(host.LibraryManager.GetNewItemId(movie.Path, movie.GetType()), movie.Id);
        return host;
    }

    // Keeps the IDs that the rest of the server works out itself.
    private sealed class RandomIdGenerator(ILibraryManager libraryManager) : IItemIdGenerator
    {
        private readonly ItemIdGenerator _serverIds = new(libraryManager);

        public Guid Create() => Guid.NewGuid();

        public Guid Create(string key, Type type, Func<Guid, bool> isUsed) => Guid.NewGuid();

        public Guid GetPartId(string path) => _serverIds.GetPartId(path);

        public Guid GetLibraryFolderId(string path) => _serverIds.GetLibraryFolderId(path);

        public Guid GetNameId<T>(string name)
            where T : BaseItem
            => _serverIds.GetNameId<T>(name);
    }
}
