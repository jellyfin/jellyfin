using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Providers;
using MediaBrowser.Providers.Movies;
using MediaBrowser.XbmcMetadata.Configuration;
using MediaBrowser.XbmcMetadata.Parsers;
using MediaBrowser.XbmcMetadata.Savers;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.XbmcMetadata.Tests.Parsers
{
    public class EpisodeNfoProviderTests
    {
        private readonly EpisodeNfoParser _parser;

        public EpisodeNfoProviderTests()
        {
            var providerManager = new Mock<IProviderManager>();

            var imdbExternalId = new ImdbExternalId();
            var externalIdInfo = new ExternalIdInfo(imdbExternalId.ProviderName, imdbExternalId.Key, imdbExternalId.Type);

            providerManager.Setup(x => x.GetExternalIdInfos(It.IsAny<IHasProviderIds>()))
                .Returns(new[] { externalIdInfo });

            var config = new Mock<IConfigurationManager>();
            config.Setup(x => x.GetConfiguration(It.IsAny<string>()))
                .Returns(new XbmcMetadataOptions());
            var user = new Mock<IUserManager>();
            var userData = new Mock<IUserDataManager>();
            var directoryService = new Mock<IDirectoryService>();

            _parser = new EpisodeNfoParser(
                new NullLogger<EpisodeNfoParser>(),
                config.Object,
                providerManager.Object,
                user.Object,
                userData.Object,
                directoryService.Object);
        }

        [Fact]
        public void Fetch_Valid_Success()
        {
            var result = new MetadataResult<Episode>()
            {
                Item = new Episode()
            };

            _parser.Fetch(result, "Test Data/The Bone Orchard.nfo", CancellationToken.None);

            var item = result.Item;
            Assert.Equal("The Bone Orchard", item.Name);
            Assert.Equal("American Gods", item.SeriesName);
            Assert.Equal(1, item.IndexNumber);
            Assert.Equal(1, item.ParentIndexNumber);
            Assert.Equal("When Shadow Moon is released from prison early after the death of his wife, he meets Mr. Wednesday and is recruited as his bodyguard. Shadow discovers that this may be more than he bargained for.", item.Overview);
            Assert.Equal(0, item.RunTimeTicks);
            Assert.Equal("16", item.OfficialRating);
            Assert.Contains("Drama", item.Genres);
            Assert.Contains("Mystery", item.Genres);
            Assert.Contains("Sci-Fi & Fantasy", item.Genres);
            Assert.Equal(new DateTime(2017, 4, 30), item.PremiereDate);
            Assert.Equal(2017, item.ProductionYear);
            Assert.Single(item.Studios);
            Assert.Contains("Starz", item.Studios);
            Assert.Equal(1, item.IndexNumberEnd);
            Assert.Equal(2, item.AirsAfterSeasonNumber);
            Assert.Equal(3, item.AirsBeforeSeasonNumber);
            Assert.Equal(1, item.AirsBeforeEpisodeNumber);
            Assert.Equal("tt5017734", item.ProviderIds[MetadataProvider.Imdb.ToString()]);
            Assert.Equal("1276153", item.ProviderIds[MetadataProvider.Tmdb.ToString()]);

            // Credits
            var writers = result.People.Where(x => x.Type == PersonKind.Writer).ToArray();
            Assert.Equal(2, writers.Length);
            Assert.Contains("Bryan Fuller", writers.Select(x => x.Name));
            Assert.Contains("Michael Green", writers.Select(x => x.Name));

            // Directors
            var directors = result.People.Where(x => x.Type == PersonKind.Director).ToArray();
            Assert.Single(directors);
            Assert.Contains("David Slade", directors.Select(x => x.Name));

            // Actors
            var actors = result.People.Where(x => x.Type == PersonKind.Actor).ToArray();
            Assert.Equal(11, actors.Length);
            // Only test one actor
            var shadow = actors.FirstOrDefault(x => x.Role.Equals("Shadow Moon", StringComparison.Ordinal));
            Assert.NotNull(shadow);
            Assert.Equal("Ricky Whittle", shadow!.Name);
            Assert.Equal(0, shadow!.SortOrder);
            Assert.Equal("http://image.tmdb.org/t/p/original/cjeDbVfBp6Qvb3C74Dfy7BKDTQN.jpg", shadow!.ImageUrl);

            Assert.Equal(new DateTime(2017, 10, 7, 14, 25, 47), item.DateCreated);
        }

        [Fact]
        public void Fetch_Valid_MultiEpisode_Success()
        {
            var result = new MetadataResult<Episode>()
            {
                Item = new Episode()
            };

            _parser.Fetch(result, "Test Data/Rising.nfo", CancellationToken.None);

            var item = result.Item;
            Assert.Equal("Rising (1) / Rising (2)", item.Name);
            Assert.Equal(1, item.IndexNumber);
            Assert.Equal(2, item.IndexNumberEnd);
            Assert.Equal(1, item.ParentIndexNumber);
            Assert.Equal("A new Stargate team embarks on a dangerous mission to a distant galaxy, where they discover a mythical lost city -- and a deadly new enemy. / Sheppard tries to convince Weir to mount a rescue mission to free Colonel Sumner, Teyla, and the others captured by the Wraith.", item.Overview);
            Assert.Equal(new DateTime(2004, 7, 16), item.PremiereDate);
            Assert.Equal(2004, item.ProductionYear);
        }

        [Fact]
        public void Fetch_Valid_MultiEpisode_Unordered_Success()
        {
            var result = new MetadataResult<Episode>()
            {
                Item = new Episode()
            };

            _parser.Fetch(result, "Test Data/Rising-Reversed.nfo", CancellationToken.None);

            var item = result.Item;
            // The episodedetails blocks are stored in descending order, the merged episode must still be in ascending order
            Assert.Equal("Rising (1) / Rising (2)", item.Name);
            Assert.Equal(1, item.IndexNumber);
            Assert.Equal(2, item.IndexNumberEnd);
            Assert.Equal(1, item.ParentIndexNumber);
            Assert.Equal("A new Stargate team embarks on a dangerous mission to a distant galaxy, where they discover a mythical lost city -- and a deadly new enemy. / Sheppard tries to convince Weir to mount a rescue mission to free Colonel Sumner, Teyla, and the others captured by the Wraith.", item.Overview);
            Assert.Equal(new DateTime(2004, 7, 16), item.PremiereDate);
            Assert.Equal(2004, item.ProductionYear);
        }

        [Fact]
        public void Fetch_Valid_MultiEpisode_With_Missing_Tags_Success()
        {
            var result = new MetadataResult<Episode>()
            {
                Item = new Episode()
            };

            _parser.Fetch(result, "Test Data/Stargate Atlantis S01E01-E04.nfo", CancellationToken.None);

            var item = result.Item;
            // <title> provided for episode 1, 3 and 4
            Assert.Equal("Rising / Hide and Seek / Thirty-Eight Minutes", item.Name);
            // <originaltitle> provided for all episodes
            Assert.Equal("Rising (1) / Rising (2) / Hide and Seek / Thirty-Eight Minutes", item.OriginalTitle);
            Assert.Equal(1, item.IndexNumber);
            Assert.Equal(4, item.IndexNumberEnd);
            Assert.Equal(1, item.ParentIndexNumber);
            // <plot> only provided for episode 1
            Assert.Equal("A new Stargate team embarks on a dangerous mission to a distant galaxy, where they discover a mythical lost city -- and a deadly new enemy.", item.Overview);
            Assert.Equal(new DateTime(2004, 7, 16), item.PremiereDate);
            Assert.Equal(2004, item.ProductionYear);
        }

        [Fact]
        public void Parse_GivenFileWithThumbWithoutAspect_Success()
        {
            var result = new MetadataResult<Episode>
            {
                Item = new Episode()
            };

            _parser.Fetch(result, "Test Data/Sonarr-Thumb.nfo", CancellationToken.None);

            Assert.Single(result.RemoteImages, x => x.Type == ImageType.Primary);
            Assert.Equal("https://artworks.thetvdb.com/banners/episodes/359095/7081317.jpg", result.RemoteImages.First(x => x.Type == ImageType.Primary).Url);
        }

        [Fact]
        public void Fetch_WithNullItem_ThrowsArgumentException()
        {
            var result = new MetadataResult<Episode>();

            Assert.Throws<ArgumentException>(() => _parser.Fetch(result, "Test Data/The Bone Orchard.nfo", CancellationToken.None));
        }

        [Fact]
        public void Fetch_NullResult_ThrowsArgumentException()
        {
            var result = new MetadataResult<Episode>()
            {
                Item = new Episode()
            };

            Assert.Throws<ArgumentException>(() => _parser.Fetch(result, string.Empty, CancellationToken.None));
        }

        [Theory]
        [InlineData("title-pt1 / title-pt2", "title-pt1 / title-pt2", "title-pt1 / title-pt2")]
        [InlineData("title-pt1 / title-pt2", "title-pt2", "title-pt1 / title-pt2")]
        [InlineData("title-pt1 / title-pt2", "title-pt1", "title-pt1 / title-pt2")]
        [InlineData("title-pt1", "title-pt1 / title-pt2", "title-pt1 / title-pt2")]
        [InlineData("title-pt1 / title-pt2", "title-pt2 / title-pt3", "title-pt1 / title-pt2 / title-pt3")]
        [InlineData("Pilot", "Pilot", "Pilot")]
        [InlineData("The End (1) / The End (2)", "the end (2)", "The End (1) / The End (2)")]
        [InlineData("Face / Off", "Payback", "Face / Off / Payback")]
        [InlineData("Yes / No / Yes", "Finale", "Yes / No / Yes / Finale")]
        [InlineData("Bye Bye Birdie", "Bye Bye Baby", "Bye Bye Birdie / Bye Bye Baby")]
        [InlineData(null, "Rising (2)", "Rising (2)")]
        [InlineData("Rising (1)", "", "Rising (1)")]
        [InlineData(null, null, null)]
        public void Fetch_MultiEpisode_MergesIdempotentlyWithoutDuplicating(string? first, string? second, string? expected)
        {
            var xml = BuildBlock(1, first, first, first) + BuildBlock(2, second, second, second);
            var item = FetchFromXml(xml);

            Assert.Equal(expected, item.Name);
            Assert.Equal(expected, item.OriginalTitle);
            Assert.Equal(expected, item.Overview);
            Assert.Equal(1, item.IndexNumber);
            Assert.Equal(2, item.IndexNumberEnd);
        }

        [Fact]
        public void Fetch_SingleEpisode_WithLegitimateSlash_PreservesTitle()
        {
            var item = FetchFromXml(BuildBlock(1, "Yes / No / Yes", "Love / Hate"));

            Assert.Equal("Yes / No / Yes", item.Name);
            Assert.Equal("Love / Hate", item.OriginalTitle);
        }

        [Fact]
        public void Fetch_MultiEpisode_RepeatedRefreshLoop_TitleLengthStaysConstant()
        {
            var current = FetchFromXml(BuildBlock(17, "The End (1)", "The End (1)", "Plot 1") + BuildBlock(18, "The End (2)", "The End (2)", "Plot 2"));
            Assert.Equal("The End (1) / The End (2)", current.Name);
            Assert.Equal("The End (1) / The End (2)", current.OriginalTitle);
            Assert.Equal("Plot 1 / Plot 2", current.Overview);

            var expectedLength = current.Name.Length;
            for (var i = 0; i < 5; i++)
            {
                current = FetchFromXml(BuildBlock(17, current.Name, current.OriginalTitle, current.Overview) + BuildBlock(18, current.Name, current.OriginalTitle, current.Overview));

                Assert.Equal(expectedLength, current.Name.Length);
                Assert.Equal(expectedLength, current.OriginalTitle.Length);
                Assert.Equal("The End (1) / The End (2)", current.Name);
                Assert.Equal("The End (1) / The End (2)", current.OriginalTitle);
                Assert.Equal("Plot 1 / Plot 2", current.Overview);
            }
        }

        [Fact]
        public async Task SaveAndFetch_MultiEpisode_RoundTrip_RemainsUnchanged()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "jellyfin-nfo-roundtrip-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var videoPath = Path.Combine(tempDir, "Show - S02E01-E02.mkv");
                var nfoPath = Path.ChangeExtension(videoPath, ".nfo");
                var cancellationToken = TestContext.Current.CancellationToken;
                await File.WriteAllTextAsync(nfoPath, BuildBlock(1, "title-pt1", "orig-pt1", "plot-pt1") + BuildBlock(2, "title-pt2", "orig-pt2", "plot-pt2"), cancellationToken);

                var serverConfig = new Mock<IServerConfigurationManager>();
                serverConfig.Setup(x => x.GetConfiguration(It.IsAny<string>())).Returns(new XbmcMetadataOptions());
                serverConfig.Setup(x => x.Configuration).Returns(new ServerConfiguration());
                var libraryManager = new Mock<ILibraryManager>();
                libraryManager.Setup(x => x.GetPeople(It.IsAny<BaseItem>())).Returns(Array.Empty<PersonInfo>());

                var saver = new EpisodeNfoSaver(
                    Mock.Of<IFileSystem>(),
                    serverConfig.Object,
                    libraryManager.Object,
                    Mock.Of<IUserManager>(),
                    Mock.Of<IUserDataManager>(),
                    NullLogger<EpisodeNfoSaver>.Instance);

                for (var i = 0; i < 3; i++)
                {
                    var result = new MetadataResult<Episode> { Item = new TestEpisode { Path = videoPath } };
                    _parser.Fetch(result, nfoPath, cancellationToken);

                    Assert.Equal("title-pt1 / title-pt2", result.Item.Name);
                    Assert.Equal("orig-pt1 / orig-pt2", result.Item.OriginalTitle);
                    Assert.Equal("plot-pt1 / plot-pt2", result.Item.Overview);
                    Assert.Equal(1, result.Item.IndexNumber);
                    Assert.Equal(2, result.Item.IndexNumberEnd);

                    await saver.SaveAsync(result.Item, cancellationToken);
                }
            }
            finally
            {
                Directory.Delete(tempDir, true);
            }
        }

        private static string BuildBlock(int episode, string? title, string? originalTitle = null, string? plot = null)
        {
            var titleTag = title is null ? string.Empty : $"<title>{title}</title>";
            var origTag = originalTitle is null ? string.Empty : $"<originaltitle>{originalTitle}</originaltitle>";
            var plotTag = plot is null ? string.Empty : $"<plot>{plot}</plot>";
            return $"<episodedetails><season>2</season><episode>{episode}</episode>{titleTag}{origTag}{plotTag}</episodedetails>";
        }

        private Episode FetchFromXml(string xml)
        {
            var tempPath = Path.Combine(Path.GetTempPath(), $"jellyfin-episode-nfo-{Guid.NewGuid():N}.nfo");
            try
            {
                File.WriteAllText(tempPath, xml);
                var result = new MetadataResult<Episode> { Item = new Episode() };
                _parser.Fetch(result, tempPath, CancellationToken.None);
                return result.Item;
            }
            finally
            {
                File.Delete(tempPath);
            }
        }

        private sealed class TestEpisode : Episode
        {
            public override IReadOnlyList<MediaStream> GetMediaStreams() => Array.Empty<MediaStream>();
        }
    }
}
