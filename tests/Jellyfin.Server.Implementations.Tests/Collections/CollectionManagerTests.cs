using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.Collections;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Collections;

public class CollectionManagerTests
{
    private static (CollectionManager Manager, Mock<ILibraryManager> LibraryManager) CreateManager(List<VirtualFolderInfo> virtualFolders)
    {
        var rootFolder = new Mock<AggregateFolder>();
        rootFolder.SetupGet(f => f.Children).Returns(Array.Empty<BaseItem>());

        var libraryManager = new Mock<ILibraryManager>();
        libraryManager.SetupGet(m => m.RootFolder).Returns(rootFolder.Object);
        libraryManager.Setup(m => m.GetVirtualFolders()).Returns(virtualFolders);

        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(f => f.AreEqual(It.IsAny<string>(), It.IsAny<string>()))
            .Returns((string a, string b) => string.Equals(a, b, StringComparison.Ordinal));

        var localization = new Mock<ILocalizationManager>();
        localization.Setup(l => l.GetServerLocalizedString("Collections")).Returns("Collections");

        var manager = new CollectionManager(
            libraryManager.Object,
            Mock.Of<IApplicationPaths>(),
            localization.Object,
            fileSystem.Object,
            Mock.Of<ILibraryMonitor>(),
            NullLoggerFactory.Instance,
            Mock.Of<IProviderManager>(),
            Mock.Of<ILinkedChildrenService>());

        return (manager, libraryManager);
    }

    [Fact]
    public async Task EnsureLibraryFolder_LibraryAlreadyUsesPathButIsUnresolved_DoesNotAddAnotherLibrary()
    {
        var dir = Path.Combine(Path.GetTempPath(), "jf-collections-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, "collections");
        try
        {
            var (manager, libraryManager) = CreateManager(
                [new VirtualFolderInfo { Name = "Collections", Locations = [path] }]);

            var result = await manager.EnsureLibraryFolder(path, true);

            Assert.Null(result);
            libraryManager.Verify(
                m => m.AddVirtualFolder(It.IsAny<string>(), It.IsAny<CollectionTypeOptions?>(), It.IsAny<LibraryOptions>(), It.IsAny<bool>()),
                Times.Never);
            libraryManager.Verify(m => m.ValidateTopLibraryFolders(It.IsAny<CancellationToken>(), It.IsAny<bool>()), Times.Once);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
    }

    [Fact]
    public async Task EnsureLibraryFolder_NoLibraryUsesPath_AddsOneLibrary()
    {
        var dir = Path.Combine(Path.GetTempPath(), "jf-collections-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(dir, "collections");
        try
        {
            var (manager, libraryManager) = CreateManager([]);

            await manager.EnsureLibraryFolder(path, true);

            libraryManager.Verify(
                m => m.AddVirtualFolder("Collections", CollectionTypeOptions.boxsets, It.IsAny<LibraryOptions>(), true),
                Times.Once);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
    }
}
