using System.Linq;
using System.Threading.Tasks;
using Emby.Server.Implementations.Localization;
using Jellyfin.Api.Controllers;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Library;

public class LanguageFiltersTests
{
    [Theory]
    [InlineData("English", "eng", "en", "eng")]
    [InlineData("Portuguese", "por", "por", "pt")]
    [InlineData("Portuguese (Brazil)", "pt-br", "pt-BR", "pob")]
    [InlineData("Chinese (Simplified)", "zh-cn", "zh-cn", "zh-Hans")]
    [InlineData("Chinese (Traditional)", "zh-tw", "zh-hant")]
    [InlineData("custom", "custom", "custom")]
    public async Task GetQueryFilters_EquivalentLanguageCodes_AreListedOnce(string name, string value, params string[] languages)
    {
        var localizationManager = new LocalizationManager(Mock.Of<IServerConfigurationManager>(), new NullLogger<LocalizationManager>());
        await localizationManager.LoadAll();

        var libraryManager = new Mock<ILibraryManager>();
        libraryManager
            .Setup(l => l.GetGenres(It.IsAny<InternalItemsQuery>()))
            .Returns(new QueryResult<(BaseItem Item, ItemCounts ItemCounts)>());
        libraryManager
            .Setup(l => l.GetMediaStreamLanguages(It.IsAny<MediaStreamType>(), It.IsAny<InternalItemsQuery>()))
            .Returns(languages);

        var controller = new FilterController(libraryManager.Object, Mock.Of<IUserManager>(), localizationManager)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var filters = controller.GetQueryFilters(null, null, [BaseItemKind.Movie], null, null, null, null, null, null, null).Value!;

        Assert.Equal((name, value), filters.AudioLanguages.Select(l => (l.Name, l.Value)).Single());
        Assert.Equal((name, value), filters.SubtitleLanguages.Select(l => (l.Name, l.Value)).Single());
    }
}
