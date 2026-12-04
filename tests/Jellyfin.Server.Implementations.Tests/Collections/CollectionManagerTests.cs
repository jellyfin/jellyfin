using System;
using System.IO;
using System.Threading.Tasks;
using Emby.Server.Implementations.Collections;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Collections;

public class CollectionManagerTests : IDisposable
{
    private readonly Mock<ILibraryManager> _libraryManagerMock;
    private readonly CollectionManager _collectionManager;
    private readonly AggregateFolder _rootFolder;
    private readonly string _dataPath;

    public CollectionManagerTests()
    {
        _dataPath = Path.Combine(Path.GetTempPath(), "jellyfin-18794-" + Guid.NewGuid().ToString("N"));
        _rootFolder = new AggregateFolder { Children = [] };

        // Reloading children after they are dropped queries the repository.
        var itemRepository = new Mock<IItemRepository>();
        itemRepository.Setup(x => x.GetItemList(It.IsAny<InternalItemsQuery>()))
            .Returns(Array.Empty<BaseItem>());
        BaseItem.ItemRepository = itemRepository.Object;

        _libraryManagerMock = new Mock<ILibraryManager>();
        _libraryManagerMock.SetupGet(x => x.RootFolder).Returns(_rootFolder);
        _libraryManagerMock.Setup(x => x.GetVirtualFolders()).Returns([]);

        var appPathsMock = new Mock<IApplicationPaths>();
        appPathsMock.SetupGet(x => x.DataPath).Returns(_dataPath);

        var fileSystemMock = new Mock<IFileSystem>();
        fileSystemMock.Setup(x => x.AreEqual(It.IsAny<string>(), It.IsAny<string>()))
            .Returns((string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase));
        fileSystemMock.Setup(x => x.ContainsSubPath(It.IsAny<string>(), It.IsAny<string>())).Returns(false);

        var localizationManagerMock = new Mock<ILocalizationManager>();
        localizationManagerMock.Setup(x => x.GetServerLocalizedString(It.IsAny<string>())).Returns("Collections");

        var loggerFactoryMock = new Mock<ILoggerFactory>();
        loggerFactoryMock.Setup(x => x.CreateLogger(It.IsAny<string>())).Returns(Mock.Of<ILogger<CollectionManager>>());

        _collectionManager = new CollectionManager(
            _libraryManagerMock.Object,
            appPathsMock.Object,
            localizationManagerMock.Object,
            fileSystemMock.Object,
            Mock.Of<ILibraryMonitor>(),
            loggerFactoryMock.Object,
            Mock.Of<IProviderManager>(),
            Mock.Of<ILinkedChildrenService>());
    }

    public void Dispose()
    {
        if (Directory.Exists(_dataPath))
        {
            Directory.Delete(_dataPath, true);
        }
    }

    [Fact]
    public async Task EnsureLibraryFolder_DoesNotAddDuplicateLibrary()
    {
        var collectionsPath = Path.Combine(_dataPath, "collections");
        _libraryManagerMock.Setup(x => x.GetVirtualFolders()).Returns(
        [
            new VirtualFolderInfo { Name = "Collections", Locations = [collectionsPath] }
        ]);

        var folder = await _collectionManager.GetCollectionsFolder(true).ConfigureAwait(false);

        Assert.Null(folder);
        _libraryManagerMock.Verify(
            x => x.AddVirtualFolder(It.IsAny<string>(), It.IsAny<CollectionTypeOptions?>(), It.IsAny<LibraryOptions>(), It.IsAny<bool>()),
            Times.Never);
    }

    [Fact]
    public async Task EnsureLibraryFolder_AddsLibraryWhenNoneExists()
    {
        var folder = await _collectionManager.GetCollectionsFolder(true).ConfigureAwait(false);

        Assert.Null(folder);
        _libraryManagerMock.Verify(
            x => x.AddVirtualFolder("Collections", CollectionTypeOptions.boxsets, It.IsAny<LibraryOptions>(), true),
            Times.Once);
    }
}
