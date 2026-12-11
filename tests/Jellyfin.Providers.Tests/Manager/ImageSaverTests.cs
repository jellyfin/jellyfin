using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Providers.Manager;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Providers.Tests.Manager
{
    public class ImageSaverTests : IDisposable
    {
        private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "ImageSaverTests-" + Guid.NewGuid().ToString("N"));

        private readonly IServerConfigurationManager _previousConfigurationManager = BaseItem.ConfigurationManager;
        private readonly ILibraryManager _previousLibraryManager = BaseItem.LibraryManager;

        public void Dispose()
        {
            BaseItem.ConfigurationManager = _previousConfigurationManager;
            BaseItem.LibraryManager = _previousLibraryManager;

            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, true);
            }

            GC.SuppressFinalize(this);
        }

        [Theory]
        [InlineData(ImageSavingConvention.Legacy)]
        [InlineData(ImageSavingConvention.Compatible)]
        public async Task SaveImage_FolderlessSeason_DoesNotThrow(ImageSavingConvention convention)
        {
            // A series stored flat: episodes sit directly in the series folder, so the
            // synthetic season has no folder of its own and no season number.
            // Regression test for #18832: requesting the season poster used to return
            // 500 with ArgumentNullException from Path.Combine in GetStandardSavePath.
            var seriesPath = Path.Combine(_tempDir, "series");
            var series = new Series
            {
                Id = Guid.NewGuid(),
                Name = "Series",
                Path = seriesPath
            };

            var season = new Season
            {
                Id = Guid.NewGuid(),
                Name = "Season 1",
                SeriesId = series.Id
            };

            var metadataPath = Path.Combine(_tempDir, "metadata");
            Directory.CreateDirectory(metadataPath);
            Directory.CreateDirectory(seriesPath);

            var applicationPaths = new Mock<IApplicationPaths>();
            applicationPaths.SetupGet(a => a.InternalMetadataPath).Returns(metadataPath);

            var configurationManager = new Mock<IServerConfigurationManager>();
            configurationManager.SetupGet(c => c.Configuration).Returns(new ServerConfiguration { ImageSavingConvention = convention });
            configurationManager.SetupGet(c => c.ApplicationPaths).Returns(applicationPaths.Object);

            var libraryManager = new Mock<ILibraryManager>();
            libraryManager.Setup(m => m.GetLibraryOptions(It.IsAny<BaseItem>())).Returns(new LibraryOptions { SaveLocalMetadata = true });
            libraryManager.Setup(m => m.GetItemById(It.IsAny<Guid>())).Returns(series);

            BaseItem.ConfigurationManager = configurationManager.Object;
            BaseItem.LibraryManager = libraryManager.Object;

            var fileSystem = new Mock<IFileSystem>();
            fileSystem.Setup(f => f.GetFileInfo(It.IsAny<string>()))
                .Returns((string path) => new FileSystemMetadata { FullName = path, Name = Path.GetFileName(path), Exists = true });

            var imageSaver = new ImageSaver(
                configurationManager.Object,
                new Mock<ILibraryMonitor>().Object,
                fileSystem.Object,
                NullLogger<ImageSaver>.Instance);

            await using var image = new MemoryStream(new byte[] { 1, 2, 3 });
            await imageSaver.SaveImage(season, image, "image/jpeg", ImageType.Primary, null, CancellationToken.None);

            // The image is cached under the internal metadata path instead of next to
            // a series folder that the season does not have.
            var savedImage = season.GetImageInfo(ImageType.Primary, 0);
            Assert.NotNull(savedImage);
            Assert.StartsWith(metadataPath, savedImage.Path);
            Assert.True(File.Exists(savedImage.Path));
        }
    }
}
