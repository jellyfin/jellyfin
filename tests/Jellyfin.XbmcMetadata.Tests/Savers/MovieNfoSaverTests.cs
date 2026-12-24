using System.IO;
using System.Linq;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.XbmcMetadata.Savers;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.XbmcMetadata.Tests.Savers
{
    // Covers where the movie NFO saver writes: an NFO that already sits next to the movie has to
    // be updated instead of a second movie.nfo being created beside it.
    public class MovieNfoSaverTests
    {
        [Fact]
        public void GetSavePath_ExistingMovieNameNfo_IsUpdated()
        {
            var movie = new Movie { Path = "/media/movies/Avengers Endgame/Avengers Endgame.mp4" };
            var existingNfo = Path.ChangeExtension(movie.Path, ".nfo");

            var savePath = CreateSaver(existingNfo).GetSavePath(movie);

            Assert.Equal(existingNfo, savePath);
        }

        [Fact]
        public void GetSavePath_ExistingVideoTsNfo_IsUpdated()
        {
            var movie = new Movie { Path = "/media/movies/Avengers Endgame", VideoType = VideoType.Dvd };
            var existingNfo = Path.Combine("/media/movies/Avengers Endgame", "VIDEO_TS", "VIDEO_TS.nfo");

            var savePath = CreateSaver(existingNfo).GetSavePath(movie);

            Assert.Equal(existingNfo, savePath);
        }

        [Fact]
        public void GetSavePath_NoNfoYet_KeepsMovieNfo()
        {
            var movie = new Movie { Path = "/media/movies/Avengers Endgame/Avengers Endgame.mp4" };
            var expected = Path.Combine(Path.GetDirectoryName(movie.Path)!, "movie.nfo");

            var savePath = CreateSaver().GetSavePath(movie);

            Assert.Equal(expected, savePath);
        }

        [Fact]
        public void GetSavePath_MixedFolderWithoutNfo_KeepsMovieNameNfo()
        {
            var movie = new Movie { Path = "/media/movies/Avengers Endgame.mp4", IsInMixedFolder = true };
            var expected = Path.ChangeExtension(movie.Path, ".nfo");

            var savePath = CreateSaver().GetSavePath(movie);

            Assert.Equal(expected, savePath);
        }

        private static MovieNfoSaver CreateSaver(params string[] existingPaths)
        {
            var fileSystem = new Mock<IFileSystem>();
            fileSystem
                .Setup(f => f.FileExists(It.IsAny<string>()))
                .Returns((string path) => existingPaths.Contains(path));

            return new MovieNfoSaver(
                fileSystem.Object,
                Mock.Of<IServerConfigurationManager>(),
                Mock.Of<ILibraryManager>(),
                Mock.Of<IUserManager>(),
                Mock.Of<IUserDataManager>(),
                NullLogger<MovieNfoSaver>.Instance);
        }
    }
}
