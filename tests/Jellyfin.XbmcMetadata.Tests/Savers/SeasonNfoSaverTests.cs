using System;
using System.IO;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.IO;
using MediaBrowser.XbmcMetadata.Savers;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.XbmcMetadata.Tests.Savers
{
    public sealed class SeasonNfoSaverTests : IDisposable
    {
        private readonly string _root;
        private readonly SeasonNfoSaver _saver;

        public SeasonNfoSaverTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "season-nfo-saver-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);

            var config = new Mock<IServerConfigurationManager>();
            config.Setup(c => c.GetConfiguration(It.IsAny<string>())).Returns(new XbmcMetadataOptions());

            _saver = new SeasonNfoSaver(
                new Mock<IFileSystem>().Object,
                config.Object,
                new Mock<ILibraryManager>().Object,
                new Mock<IUserManager>().Object,
                new Mock<IUserDataManager>().Object,
                new NullLogger<SeasonNfoSaver>());
        }

        public void Dispose()
        {
            Directory.Delete(_root, true);
        }

        [Theory]
        [InlineData(ItemUpdateType.MetadataImport)]
        [InlineData(ItemUpdateType.MetadataDownload)]
        [InlineData(ItemUpdateType.MetadataEdit)]
        public void IsEnabledFor_NeverRefreshedSeasonWithNfo_DoesNotWriteBeforeRead(ItemUpdateType updateType)
        {
            var season = CreateSeason("Season 01 - Renamed", refreshed: false);
            File.WriteAllText(Path.Combine(season.Path, "season.nfo"), "<season><title>Hand Written</title></season>");

            Assert.False(_saver.IsEnabledFor(season, updateType));
        }

        [Fact]
        public void IsEnabledFor_RefreshedSeasonWithNfo_ImportUpdatesFile()
        {
            var season = CreateSeason("Season 01", refreshed: true);
            File.WriteAllText(Path.Combine(season.Path, "season.nfo"), "<season><title>Hand Written</title></season>");

            Assert.True(_saver.IsEnabledFor(season, ItemUpdateType.MetadataImport));
        }

        [Fact]
        public void IsEnabledFor_NeverRefreshedSeasonWithoutNfo_ImportDoesNotWrite()
        {
            var season = CreateSeason("Season 01", refreshed: false);

            Assert.False(_saver.IsEnabledFor(season, ItemUpdateType.MetadataImport));
        }

        [Fact]
        public void IsEnabledFor_NeverRefreshedSeasonWithoutNfo_DownloadWrites()
        {
            var season = CreateSeason("Season 01", refreshed: false);

            Assert.True(_saver.IsEnabledFor(season, ItemUpdateType.MetadataDownload));
        }

        private LocalSeason CreateSeason(string folder, bool refreshed)
        {
            var path = Path.Combine(_root, folder);
            Directory.CreateDirectory(path);

            return new LocalSeason
            {
                Name = "Season 1",
                Path = path,
                DateLastRefreshed = refreshed ? DateTime.UtcNow : DateTime.MinValue
            };
        }

        /// <summary>
        /// Avoids the path protocol lookup, which needs the shared <see cref="BaseItem.MediaSourceManager"/> static.
        /// </summary>
        private sealed class LocalSeason : Season
        {
            public override bool SupportsLocalMetadata => true;
        }
    }
}
