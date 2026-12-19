using System.IO;
using System.Linq;
using AutoFixture;
using AutoFixture.AutoMoq;
using MediaBrowser.MediaEncoding.Encoder;
using MediaBrowser.Model.IO;
using Moq;
using Xunit;

namespace Jellyfin.MediaEncoding.Tests.Encoder
{
    public class MediaEncoderDvdTests
    {
        private const string DvdPath = "/dvd";
        private const long MaxVobSize = 1073739776;

        [Fact]
        public void GetPrimaryPlaylistVobFiles_SmallLastVob_IsIncluded()
        {
            var result = GetVobs(
                ("VIDEO_TS.VOB", 2000000),
                ("VTS_01_0.VOB", 100000),
                ("VTS_01_1.VOB", MaxVobSize),
                ("VTS_01_2.VOB", MaxVobSize),
                ("VTS_01_3.VOB", 400000000));

            Assert.Equal(["VTS_01_1.VOB", "VTS_01_2.VOB", "VTS_01_3.VOB"], result);
        }

        [Fact]
        public void GetPrimaryPlaylistVobFiles_SmallTitle_IsExcluded()
        {
            var result = GetVobs(
                ("VTS_01_1.VOB", 50000000),
                ("VTS_02_1.VOB", MaxVobSize),
                ("VTS_02_2.VOB", 400000000));

            Assert.Equal(["VTS_02_1.VOB", "VTS_02_2.VOB"], result);
        }

        [Fact]
        public void GetPrimaryPlaylistVobFiles_NoBigTitle_UsesFirstTitle()
        {
            var result = GetVobs(
                ("VTS_01_1.VOB", 300000000),
                ("VTS_02_1.VOB", 200000000));

            Assert.Equal(["VTS_01_1.VOB"], result);
        }

        private static string[] GetVobs(params (string Name, long Length)[] files)
        {
            var fixture = new Fixture().Customize(new AutoMoqCustomization());
            var fileSystem = fixture.Freeze<Mock<IFileSystem>>();
            fileSystem
                .Setup(x => x.GetFileNameWithoutExtension(It.IsAny<FileSystemMetadata>()))
                .Returns((FileSystemMetadata f) => Path.GetFileNameWithoutExtension(f.Name));
            fileSystem
                .Setup(x => x.GetFiles(DvdPath, It.IsAny<bool>()))
                .Returns(files.Select(f => new FileSystemMetadata
                {
                    Name = f.Name,
                    FullName = Path.Join(DvdPath, f.Name),
                    Extension = Path.GetExtension(f.Name),
                    Length = f.Length
                }));

            return fixture.Create<MediaEncoder>()
                .GetPrimaryPlaylistVobFiles(DvdPath, null)
                .Select(f => Path.GetFileName(f)!)
                .ToArray();
        }
    }
}
