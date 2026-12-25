using System;
using System.IO;
using System.Threading.Tasks;
using AutoFixture;
using AutoFixture.AutoMoq;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.MediaEncoding.Transcoding;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.IO;
using Moq;
using Xunit;

namespace Jellyfin.MediaEncoding.Tests.Transcoding;

public class TranscodeManagerTests
{
    private static (TranscodeManager Manager, Mock<IFileSystem> FileSystem) CreateManager()
    {
        var fixture = new Fixture().Customize(new AutoMoqCustomization { ConfigureMembers = true });
        fixture.Freeze<Mock<IServerConfigurationManager>>()
            .Setup(x => x.GetConfiguration("encoding"))
            .Returns(new EncodingOptions());
        var fileSystem = fixture.Freeze<Mock<IFileSystem>>();
        var manager = fixture.Create<TranscodeManager>();
        return (manager, fileSystem);
    }

    [Fact]
    public async Task DeletePartialStreamFiles_HlsLockedOnFirstAttempt_RetriesAndDeletesAllFiles()
    {
        var (manager, fileSystem) = CreateManager();
        var playlistPath = Path.Combine(Path.GetTempPath(), "stream123.m3u8");
        var segment0 = Path.Combine(Path.GetTempPath(), "stream1230.mp4");
        var segment1 = Path.Combine(Path.GetTempPath(), "stream1231.mp4");
        var files = new[] { playlistPath, segment0, segment1 };

        fileSystem.Setup(fs => fs.GetFilePaths(It.IsAny<string>())).Returns(files);

        var attempts = 0;
        fileSystem.Setup(fs => fs.DeleteFile(segment0))
            .Callback(() =>
            {
                attempts++;
                if (attempts == 1)
                {
                    throw new IOException("The process cannot access the file because it is being used by another process.");
                }
            });

        await manager.DeletePartialStreamFiles(playlistPath, TranscodingJobType.Hls, 0, 0);

        fileSystem.Verify(fs => fs.DeleteFile(playlistPath), Times.Exactly(2));
        fileSystem.Verify(fs => fs.DeleteFile(segment0), Times.Exactly(2));
        fileSystem.Verify(fs => fs.DeleteFile(segment1), Times.Exactly(2));
    }

    [Fact]
    public async Task DeletePartialStreamFiles_HlsAlwaysLocked_StopsAtMaxRetries()
    {
        var (manager, fileSystem) = CreateManager();
        var playlistPath = Path.Combine(Path.GetTempPath(), "stream456.m3u8");
        var segment0 = Path.Combine(Path.GetTempPath(), "stream4560.mp4");

        fileSystem.Setup(fs => fs.GetFilePaths(It.IsAny<string>())).Returns(new[] { segment0 });
        fileSystem.Setup(fs => fs.DeleteFile(segment0))
            .Throws(new IOException("The process cannot access the file because it is being used by another process."));

        await manager.DeletePartialStreamFiles(playlistPath, TranscodingJobType.Hls, 8, 0);

        fileSystem.Verify(fs => fs.DeleteFile(segment0), Times.Exactly(2));
    }
}
