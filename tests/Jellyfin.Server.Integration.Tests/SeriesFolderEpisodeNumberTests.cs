using System;
using System.IO;
using System.Linq;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Emby.Server.Implementations.Library;
using Jellyfin.Extensions.Json;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests;

public sealed class SeriesFolderEpisodeNumberTests : IClassFixture<JellyfinApplicationFactory>
{
    private readonly JellyfinApplicationFactory _factory;

    public SeriesFolderEpisodeNumberTests(JellyfinApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SeriesNameContainingNumberPair_DoesNotMergeUnnumberedEpisodes()
    {
        const string LibraryName = "Series Folder Numbers";
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(await AuthHelper.CompleteStartupAsync(client));
        var cancellationToken = TestContext.Current.CancellationToken;
        var libraryManager = (LibraryManager)_factory.Services.GetRequiredService<ILibraryManager>();
        var fixture = Directory.CreateTempSubdirectory("series-folder-numbers-");

        try
        {
            var series = fixture.CreateSubdirectory("UCwD6cBY-5-83mnhYyzwEloQ");
            File.WriteAllBytes(Path.Combine(series.FullName, "aXZF1RrY9U8.mp4"), []);
            File.WriteAllBytes(Path.Combine(series.FullName, "bsTLMkA7hyc.mp4"), []);

            await libraryManager.AddVirtualFolder(
                LibraryName,
                CollectionTypeOptions.tvshows,
                new LibraryOptions
                {
                    EnableRealtimeMonitor = false,
                    PathInfos = [new MediaPathInfo(fixture.FullName)],
                    TypeOptions =
                    [
                        new TypeOptions { Type = "Series" },
                        new TypeOptions { Type = "Season" },
                        new TypeOptions { Type = "Episode" }
                    ]
                },
                refreshLibrary: false);
            await libraryManager.ValidateMediaLibraryInternal(new Progress<double>(), cancellationToken);

            var library = libraryManager.GetUserRootFolder().Children.OfType<CollectionFolder>().Single(folder => folder.Name == LibraryName);
            var result = await client.GetFromJsonAsync<QueryResult<BaseItemDto>>(
                $"Items?parentId={library.Id}&includeItemTypes=Episode&recursive=true",
                JsonDefaults.Options,
                cancellationToken);
            Assert.NotNull(result);
            Assert.Equal(["aXZF1RrY9U8", "bsTLMkA7hyc"], result.Items.Select(episode => episode.Name).Order(StringComparer.Ordinal));
            Assert.DoesNotContain(result.Items, episode => episode.ParentIndexNumber == 5 && episode.IndexNumber == 83);
        }
        finally
        {
            fixture.Delete(recursive: true);
        }
    }
}
