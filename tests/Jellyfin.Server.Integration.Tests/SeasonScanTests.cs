using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Emby.Server.Implementations.Library;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests;

public class SeasonScanTests : IClassFixture<JellyfinApplicationFactory>
{
    private readonly JellyfinApplicationFactory _factory;

    public SeasonScanTests(JellyfinApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Scan_PhysicalSeasonReplacesVirtualSeason_KeepsExistingEpisode()
    {
        using var client = _factory.CreateClient();
        await AuthHelper.CompleteStartupAsync(client);
        var library = (LibraryManager)_factory.Services.GetRequiredService<ILibraryManager>();
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var series = root.CreateSubdirectory("Example (2020)");
            var pilot = Path.Combine(series.FullName, "Example - S01E01.mkv");
            File.WriteAllBytes(pilot, []);
            var options = new LibraryOptions
            {
                PathInfos = [new MediaPathInfo { Path = root.FullName }],
                EnableAutomaticSeriesGrouping = false,
                EnableRealtimeMonitor = false,
                TypeOptions = new[] { "Series", "Season", "Episode" }
                    .Select(type => new TypeOptions { Type = type, MetadataFetchers = [], ImageFetchers = [] }).ToArray()
            };
            await library.AddVirtualFolder("TV", CollectionTypeOptions.tvshows, options, refreshLibrary: false);
            var progress = new Progress<double>();
            var token = TestContext.Current.CancellationToken;
            await library.ValidateMediaLibraryInternal(progress, token);

            var seasons = new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.Season] };
            var virtualSeason = Assert.Single(library.GetItemList(seasons));
            Assert.Null(virtualSeason.Path);
            var original = Assert.IsType<Episode>(library.FindByPath(pilot, isFolder: false));
            Assert.Equal(virtualSeason.Id, original.SeasonId);

            var physical = series.CreateSubdirectory("Example - Season 01");
            File.WriteAllBytes(Path.Combine(physical.FullName, "Example - S01E02.mkv"), []);
            await library.ValidateMediaLibraryInternal(progress, token);

            var remainingSeason = Assert.Single(library.GetItemList(seasons));
            Assert.Equal(physical.FullName, remainingSeason.Path);
            var episodes = library.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.Episode] });
            Assert.Equal(2, episodes.Count);
            Assert.Contains(episodes, e => e.Id.Equals(original.Id));
            Assert.All(episodes, e => Assert.Equal(remainingSeason.Id, Assert.IsType<Episode>(e).SeasonId));
        }
        finally
        {
            root.Delete(true);
        }
    }
}
