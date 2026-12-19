using System;
using System.IO;
using System.Threading.Tasks;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Providers.Manager;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Providers.Tests.Manager
{
    public sealed class ImageSaverTests : IDisposable
    {
        private readonly string _root;
        private readonly string _metadataPath;
        private readonly IFileSystem? _originalFileSystem;
        private readonly IServerConfigurationManager? _originalConfigurationManager;
        private readonly IRecordingsManager? _originalRecordingsManager;

        public ImageSaverTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "jellyfin-imagesaver-tests-" + Guid.NewGuid().ToString("N"));
            _metadataPath = Path.Combine(_root, "metadata");
            Directory.CreateDirectory(_metadataPath);

            _originalFileSystem = BaseItem.FileSystem;
            _originalConfigurationManager = BaseItem.ConfigurationManager;
            _originalRecordingsManager = Video.RecordingsManager;
        }

        public void Dispose()
        {
            BaseItem.FileSystem = _originalFileSystem!;
            BaseItem.ConfigurationManager = _originalConfigurationManager!;
            Video.RecordingsManager = _originalRecordingsManager!;

            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, true);
            }
        }

        [Fact]
        public async Task SaveImage_DeletingPreviousImageFails_NewImageIsStillSaved()
        {
            var item = new Movie { Id = Guid.NewGuid(), Name = "Test Movie" };

            // The existing image lives in the metadata folder and cannot be deleted,
            // as happens when the media folder is mounted read-only.
            var fileSystem = new Mock<IFileSystem>();
            fileSystem.Setup(f => f.GetFileInfo(It.IsAny<string>()))
                .Returns((string path) => new FileSystemMetadata { FullName = path });
            fileSystem.Setup(f => f.DeleteFile(It.IsAny<string>()))
                .Throws(new IOException("Read-only file system"));
            BaseItem.FileSystem = fileSystem.Object;
            Video.RecordingsManager = Mock.Of<IRecordingsManager>();

            var oldImagePath = Path.Combine(_metadataPath, "old-poster.jpg");
            await File.WriteAllBytesAsync(oldImagePath, new byte[] { 1, 2, 3 }, TestContext.Current.CancellationToken);
            item.SetImagePath(ImageType.Primary, 0, new FileSystemMetadata { FullName = oldImagePath });

            var appPaths = new Mock<IServerApplicationPaths>();
            appPaths.SetupGet(p => p.InternalMetadataPath).Returns(_metadataPath);

            var config = new Mock<IServerConfigurationManager>();
            config.SetupGet(c => c.ApplicationPaths).Returns(appPaths.Object);
            config.SetupGet(c => c.Configuration).Returns(new ServerConfiguration());
            BaseItem.ConfigurationManager = config.Object;

            var saver = new ImageSaver(config.Object, new Mock<ILibraryMonitor>().Object, fileSystem.Object, NullLogger.Instance);

            using var source = new MemoryStream(new byte[] { 4, 5, 6 });

            await saver.SaveImage(item, source, "image/jpeg", ImageType.Primary, null, false, TestContext.Current.CancellationToken);

            var newImagePath = item.GetImagePath(ImageType.Primary, 0);
            Assert.NotEqual(oldImagePath, newImagePath);
            Assert.True(File.Exists(newImagePath));
        }
    }
}
