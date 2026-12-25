using System;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using Moq;
using Xunit;

namespace Jellyfin.Controller.Tests.Entities
{
    public class SeriesGroupingTests
    {
        [Fact]
        public void CreatePresentationUniqueKey_WithTmdbIdAndAutomaticGrouping_UsesTmdbId()
        {
            var folderId = Guid.NewGuid();
            var libraryManager = new Mock<ILibraryManager>();
            libraryManager.Setup(m => m.GetLibraryOptions(It.IsAny<BaseItem>()))
                .Returns(new LibraryOptions { EnableAutomaticSeriesGrouping = true });
            libraryManager.Setup(m => m.GetCollectionFolders(It.IsAny<BaseItem>()))
                .Returns([new CollectionFolder { Id = folderId }]);

            BaseItem.LibraryManager = libraryManager.Object;

            var series1 = new Series { Name = "Futurama" };
            series1.SetProviderId(MetadataProvider.Tmdb, "615");

            var series2 = new Series { Name = "Futurama (1999)" };
            series2.SetProviderId(MetadataProvider.Tmdb, "615");

            var key1 = series1.CreatePresentationUniqueKey();
            var key2 = series2.CreatePresentationUniqueKey();

            Assert.Equal(key1, key2);
            Assert.StartsWith("615-", key1, StringComparison.Ordinal);
        }

        [Fact]
        public void CreatePresentationUniqueKey_WithNoProviderIds_FallsBackToNormalizedName()
        {
            var folderId = Guid.NewGuid();
            var libraryManager = new Mock<ILibraryManager>();
            libraryManager.Setup(m => m.GetLibraryOptions(It.IsAny<BaseItem>()))
                .Returns(new LibraryOptions { EnableAutomaticSeriesGrouping = true });
            libraryManager.Setup(m => m.GetCollectionFolders(It.IsAny<BaseItem>()))
                .Returns([new CollectionFolder { Id = folderId }]);

            BaseItem.LibraryManager = libraryManager.Object;

            var series = new Series { Name = "Futurama" };
            var key = series.CreatePresentationUniqueKey();

            Assert.StartsWith("series-futurama-", key, StringComparison.Ordinal);
        }
    }
}
