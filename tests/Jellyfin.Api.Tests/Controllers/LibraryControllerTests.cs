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

public class LibraryControllerTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GetLibraryOptionsInfo_NewLibrary_UsesServerMetadataOptions(bool isNewLibrary)
    {
        var providerManager = new Mock<IProviderManager>();
        providerManager.Setup(m => m.GetAllMetadataPlugins()).Returns(new[]
        {
            new MetadataPluginSummary
            {
                ItemType = "Episode",
                Plugins = new[]
                {
                    new MetadataPlugin { Name = "TheMovieDb", Type = MetadataPluginType.MetadataFetcher },
                    new MetadataPlugin { Name = "TheMovieDb", Type = MetadataPluginType.ImageFetcher },
                    new MetadataPlugin { Name = "Nfo", Type = MetadataPluginType.MetadataSaver }
                }
            }
        });

        var configuration = new ServerConfiguration
        {
            MetadataOptions = new[]
            {
                new MetadataOptions
                {
                    ItemType = "Episode",
                    DisabledMetadataFetchers = new[] { "DisabledFetcher" },
                    DisabledImageFetchers = new[] { "DisabledImageFetcher" },
                    DisabledMetadataSavers = new[] { "DisabledSaver" }
                }
            }
        };
        var serverConfigurationManager = new Mock<IServerConfigurationManager>();
        serverConfigurationManager.Setup(m => m.Configuration).Returns(configuration);

        var controller = new LibraryController(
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
            serverConfigurationManager.Object);

        var result = controller.GetLibraryOptionsInfo(CollectionType.tvshows, isNewLibrary).Value;

        Assert.NotNull(result);
        var episode = result.TypeOptions.Single(i => i.Type == "Episode");
        Assert.True(episode.MetadataFetchers.Single(i => i.Name == "TheMovieDb").DefaultEnabled);
        Assert.True(episode.ImageFetchers.Single(i => i.Name == "TheMovieDb").DefaultEnabled);
        Assert.True(result.MetadataSavers.Single(i => i.Name == "Nfo").DefaultEnabled);
    }
}
