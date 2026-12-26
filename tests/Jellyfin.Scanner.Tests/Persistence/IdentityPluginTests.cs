using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Scanner.Tests.Persistence;

/// <summary>
/// Scans with a provider from a plugin, for items that have nothing in common that the built-in ones look at.
/// </summary>
[Collection(ServerHostTests.Name)]
public class IdentityPluginTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Plugin_FindsMovedFile(bool hasPlugin)
    {
        const string Old = "One {tag-1}/One {tag-1}.mkv";
        const string New = "Two {tag-1}/Two {tag-1}.mkv";
        await using var host = await CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, Old), hasPlugin);
        host.AddFile(Old, 1111);
        await host.ScanAsync();
        var before = host.GetItem<Movie>(Old);
        await host.SetPlayedAsync(before);

        host.Remove("One {tag-1}");
        host.AddFile(New, 2222);
        await host.ScanAsync();

        var after = host.GetItem<Movie>(New);
        Assert.Equal((hasPlugin, hasPlugin), (before.Id.Equals(after.Id), host.IsPlayed(after)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Plugin_FindsMovedSeries(bool hasPlugin)
    {
        const string Old = "One {tag-1}/Season 1/One S01E01.mkv";
        await using var host = await CreateAsync(new FixtureLibrary("Tv", CollectionType.tvshows, Old + "\nOther/Season 1/Other S01E01.mkv"), hasPlugin);
        host.AddFile(Old, 1111);
        await host.ScanAsync();
        var before = host.GetItem<Series>("One {tag-1}");

        host.Remove("One {tag-1}");
        host.AddFile("Two {tag-1}/Season 2/Two S02E07.mkv", 2222);
        await host.ScanAsync();

        Assert.Equal(hasPlugin, before.Id.Equals(host.GetItem<Series>("Two {tag-1}").Id));
        Assert.Equal(2, host.GetItems().OfType<Series>().Count());
    }

    private static Task<PersistenceHost> CreateAsync(FixtureLibrary library, bool hasPlugin)
        => PersistenceHost.CreateAsync(library, s =>
        {
            if (hasPlugin)
            {
                s.AddSingleton<IItemIdentityProvider, TagProvider>();
            }
        });

    private sealed class TagProvider : IItemIdentityProvider
    {
        public string Name => "Tag";

        public int Order => 1000;

        public IEnumerable<IdentityKey> GetKeys(ItemIdentity item)
            => System.IO.Path.GetFileNameWithoutExtension(item.Path)?.Split('{', '}') is [_, var tag, ..] ? [IdentityKey.Create("Tag", tag)] : [];
    }
}
