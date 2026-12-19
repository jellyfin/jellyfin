using System.Linq;
using Jellyfin.Api.Controllers;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Activity;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Globalization;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Api.Tests.Controllers;

public sealed class LibraryControllerTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GetLibraryOptionsInfo_UsesConfiguredDefaults(bool isNewLibrary)
    {
        var controller = CreateController(
        [
            new MetadataOptions
            {
                ItemType = "Series",
                DisabledMetadataFetchers = ["TheTVDB"],
                DisabledImageFetchers = ["TheTVDB"]
            }
        ]);

        var result = controller.GetLibraryOptionsInfo(CollectionType.tvshows, isNewLibrary).Value!;

        // Savers follow the server configuration.
        Assert.True(result.MetadataSavers.Single(s => s.Name == "Nfo").DefaultEnabled);

        var seriesOptions = result.TypeOptions.Single(o => o.Type == "Series");
        Assert.False(seriesOptions.MetadataFetchers.Single(f => f.Name == "TheTVDB").DefaultEnabled);
        Assert.True(seriesOptions.MetadataFetchers.Single(f => f.Name == "TheMovieDb").DefaultEnabled);
        Assert.False(seriesOptions.ImageFetchers.Single(f => f.Name == "TheTVDB").DefaultEnabled);
        Assert.True(seriesOptions.ImageFetchers.Single(f => f.Name == "TheMovieDb").DefaultEnabled);

        // Item types without their own configuration keep the provider enabled.
        var seasonOptions = result.TypeOptions.Single(o => o.Type == "Season");
        Assert.True(seasonOptions.MetadataFetchers.Single(f => f.Name == "TheMovieDb").DefaultEnabled);

        var episodeOptions = result.TypeOptions.Single(o => o.Type == "Episode");
        Assert.True(episodeOptions.MetadataFetchers.Single(f => f.Name == "TheMovieDb").DefaultEnabled);
        Assert.True(episodeOptions.ImageFetchers.Single(f => f.Name == "TheMovieDb").DefaultEnabled);
    }

    [Fact]
    public void GetLibraryOptionsInfo_SaverDisabledForAllItemTypes_IsDisabled()
    {
        var controller = CreateController(
        [
            CreateDisabledSaverOptions("Series"),
            CreateDisabledSaverOptions("Season"),
            CreateDisabledSaverOptions("Episode")
        ]);

        var result = controller.GetLibraryOptionsInfo(CollectionType.tvshows, true).Value!;

        Assert.False(result.MetadataSavers.Single(s => s.Name == "Nfo").DefaultEnabled);
    }

    private static LibraryController CreateController(MetadataOptions[] metadataOptions)
    {
        var providerManager = new Mock<IProviderManager>();
        providerManager
            .Setup(p => p.GetAllMetadataPlugins())
            .Returns(
            [
                CreateSummary("Series"),
                CreateSummary("Season"),
                CreateSummary("Episode")
            ]);

        var serverConfiguration = new ServerConfiguration { MetadataOptions = metadataOptions };
        var configurationManager = new Mock<IServerConfigurationManager>();
        configurationManager
            .Setup(c => c.Configuration)
            .Returns(serverConfiguration);

        return new LibraryController(
            providerManager.Object,
            Mock.Of<ISimilarItemsManager>(),
            Mock.Of<ILibraryManager>(),
            Mock.Of<IUserManager>(),
            Mock.Of<ICollectionManager>(),
            Mock.Of<IDtoService>(),
            Mock.Of<IActivityManager>(),
            Mock.Of<ILocalizationManager>(),
            Mock.Of<ILibraryMonitor>(),
            Mock.Of<ILogger<LibraryController>>(),
            configurationManager.Object);
    }

    private static MetadataOptions CreateDisabledSaverOptions(string itemType)
        => new() { ItemType = itemType, DisabledMetadataSavers = ["Nfo"] };

    private static MetadataPluginSummary CreateSummary(string itemType)
        => new()
        {
            ItemType = itemType,
            Plugins =
            [
                new MetadataPlugin { Name = "Nfo", Type = MetadataPluginType.MetadataSaver },
                new MetadataPlugin { Name = "TheMovieDb", Type = MetadataPluginType.MetadataFetcher },
                new MetadataPlugin { Name = "TheTVDB", Type = MetadataPluginType.MetadataFetcher },
                new MetadataPlugin { Name = "TheMovieDb", Type = MetadataPluginType.ImageFetcher },
                new MetadataPlugin { Name = "TheTVDB", Type = MetadataPluginType.ImageFetcher }
            ]
        };
}
