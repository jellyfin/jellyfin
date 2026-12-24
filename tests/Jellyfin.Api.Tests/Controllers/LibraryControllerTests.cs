using System;
using System.Linq;
using Jellyfin.Api.Controllers;
using Jellyfin.Api.Models.LibraryDtos;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Activity;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Globalization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Api.Tests.Controllers;

// Covers the DefaultEnabled values returned by /Libraries/AvailableOptions: they have to come
// from the server's metadata configuration instead of a hardcoded list of providers, including
// when the client asks for the defaults of a new library.
public sealed class LibraryControllerTests
{
    private readonly Mock<IProviderManager> _providerManager = new();
    private readonly Mock<IServerConfigurationManager> _configurationManager = new();

    [Fact]
    public void GetLibraryOptionsInfo_NewLibrary_EnablesMetadataSaversThatAreNotDisabled()
    {
        var controller = CreateController(
            [new MetadataOptions { ItemType = "Movie" }],
            new MetadataPluginSummary
            {
                ItemType = "Movie",
                Plugins = [new MetadataPlugin { Name = "Nfo", Type = MetadataPluginType.MetadataSaver }]
            });

        var result = controller.GetLibraryOptionsInfo(CollectionType.movies, isNewLibrary: true);

        var metadataSavers = Assert.IsType<LibraryOptionsResultDto>(result.Value).MetadataSavers;
        Assert.True(Assert.Single(metadataSavers).DefaultEnabled);
    }

    [Fact]
    public void GetLibraryOptionsInfo_NewLibrary_DisablesMetadataSaversDisabledInConfiguration()
    {
        var controller = CreateController(
            [new MetadataOptions { ItemType = "Movie", DisabledMetadataSavers = ["Nfo"] }],
            new MetadataPluginSummary
            {
                ItemType = "Movie",
                Plugins = [new MetadataPlugin { Name = "Nfo", Type = MetadataPluginType.MetadataSaver }]
            });

        var result = controller.GetLibraryOptionsInfo(CollectionType.movies, isNewLibrary: true);

        var metadataSavers = Assert.IsType<LibraryOptionsResultDto>(result.Value).MetadataSavers;
        Assert.False(Assert.Single(metadataSavers).DefaultEnabled);
    }

    [Fact]
    public void GetLibraryOptionsInfo_NewLibrary_UsesConfiguredMetadataFetcherDefaults()
    {
        var controller = CreateController(
            [new MetadataOptions { ItemType = "Movie", DisabledMetadataFetchers = ["TheMovieDb"] }],
            new MetadataPluginSummary
            {
                ItemType = "Movie",
                Plugins =
                [
                    new MetadataPlugin { Name = "TheMovieDb", Type = MetadataPluginType.MetadataFetcher },
                    new MetadataPlugin { Name = "The Open Movie Database", Type = MetadataPluginType.MetadataFetcher }
                ]
            });

        var result = controller.GetLibraryOptionsInfo(CollectionType.movies, isNewLibrary: true);

        var typeOptions = Assert.Single(Assert.IsType<LibraryOptionsResultDto>(result.Value).TypeOptions);
        Assert.False(GetOption(typeOptions.MetadataFetchers, "TheMovieDb").DefaultEnabled);
        Assert.True(GetOption(typeOptions.MetadataFetchers, "The Open Movie Database").DefaultEnabled);
    }

    [Fact]
    public void GetLibraryOptionsInfo_NewLibrary_UsesConfiguredImageFetcherDefaults()
    {
        var controller = CreateController(
            [new MetadataOptions { ItemType = "Movie", DisabledImageFetchers = ["Screen Grabber"] }],
            new MetadataPluginSummary
            {
                ItemType = "Movie",
                Plugins =
                [
                    new MetadataPlugin { Name = "Screen Grabber", Type = MetadataPluginType.ImageFetcher },
                    new MetadataPlugin { Name = "Embedded Image Extractor", Type = MetadataPluginType.ImageFetcher }
                ]
            });

        var result = controller.GetLibraryOptionsInfo(CollectionType.movies, isNewLibrary: true);

        var typeOptions = Assert.Single(Assert.IsType<LibraryOptionsResultDto>(result.Value).TypeOptions);
        Assert.False(GetOption(typeOptions.ImageFetchers, "Screen Grabber").DefaultEnabled);
        Assert.True(GetOption(typeOptions.ImageFetchers, "Embedded Image Extractor").DefaultEnabled);
    }

    [Fact]
    public void GetLibraryOptionsInfo_TypeWithoutMetadataConfiguration_EnablesProvidersByDefault()
    {
        var controller = CreateController(
            [],
            new MetadataPluginSummary
            {
                ItemType = "Movie",
                Plugins =
                [
                    new MetadataPlugin { Name = "TheMovieDb", Type = MetadataPluginType.MetadataFetcher },
                    new MetadataPlugin { Name = "Screen Grabber", Type = MetadataPluginType.ImageFetcher },
                    new MetadataPlugin { Name = "Nfo", Type = MetadataPluginType.MetadataSaver }
                ]
            });

        var result = controller.GetLibraryOptionsInfo(CollectionType.movies, isNewLibrary: true);

        var dto = Assert.IsType<LibraryOptionsResultDto>(result.Value);
        var typeOptions = Assert.Single(dto.TypeOptions);
        Assert.True(GetOption(dto.MetadataSavers, "Nfo").DefaultEnabled);
        Assert.True(GetOption(typeOptions.MetadataFetchers, "TheMovieDb").DefaultEnabled);
        Assert.True(GetOption(typeOptions.ImageFetchers, "Screen Grabber").DefaultEnabled);
    }

    [Fact]
    public void GetLibraryOptionsInfo_ExistingLibrary_KeepsConfigurationDefaults()
    {
        var controller = CreateController(
            [new MetadataOptions { ItemType = "Movie", DisabledMetadataFetchers = ["TheMovieDb"] }],
            new MetadataPluginSummary
            {
                ItemType = "Movie",
                Plugins = [new MetadataPlugin { Name = "TheMovieDb", Type = MetadataPluginType.MetadataFetcher }]
            });

        var result = controller.GetLibraryOptionsInfo(CollectionType.movies);

        var typeOptions = Assert.Single(Assert.IsType<LibraryOptionsResultDto>(result.Value).TypeOptions);
        Assert.False(GetOption(typeOptions.MetadataFetchers, "TheMovieDb").DefaultEnabled);
    }

    private static LibraryOptionInfoDto GetOption(System.Collections.Generic.IReadOnlyList<LibraryOptionInfoDto> options, string name)
        => options.Single(option => string.Equals(option.Name, name, StringComparison.OrdinalIgnoreCase));

    private LibraryController CreateController(MetadataOptions[] metadataOptions, params MetadataPluginSummary[] plugins)
    {
        _configurationManager.Setup(c => c.Configuration)
            .Returns(new ServerConfiguration { MetadataOptions = metadataOptions });
        _providerManager.Setup(p => p.GetAllMetadataPlugins()).Returns(plugins);

        return new LibraryController(
            _providerManager.Object,
            Mock.Of<ISimilarItemsManager>(),
            Mock.Of<ILibraryManager>(),
            Mock.Of<IUserManager>(),
            Mock.Of<ICollectionManager>(),
            Mock.Of<IDtoService>(),
            Mock.Of<IActivityManager>(),
            Mock.Of<ILocalizationManager>(),
            Mock.Of<ILibraryMonitor>(),
            NullLogger<LibraryController>.Instance,
            _configurationManager.Object);
    }
}
