using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Emby.Naming.Common;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Lyrics;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Providers.MediaInfo;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Providers.Tests.MediaInfo;

public class ProbeProviderTests
{
    private readonly Mock<IMediaEncoder> _mediaEncoder = new();
    private readonly Mock<IChapterManager> _chapterManager = new();
    private readonly ProbeProvider _probeProvider;

    public ProbeProviderTests()
    {
        var mediaSourceManager = new Mock<IMediaSourceManager>();
        mediaSourceManager.Setup(m => m.GetPathProtocol(It.IsAny<string>()))
            .Returns(MediaProtocol.File);

        // prep BaseItem and Video for calls made that expect managers
        BaseItem.MediaSourceManager = mediaSourceManager.Object;
        Video.RecordingsManager = Mock.Of<IRecordingsManager>();

        _probeProvider = new ProbeProvider(
            mediaSourceManager.Object,
            _mediaEncoder.Object,
            Mock.Of<IBlurayExaminer>(),
            Mock.Of<ILocalizationManager>(),
            _chapterManager.Object,
            Mock.Of<IServerConfigurationManager>(),
            Mock.Of<ISubtitleManager>(),
            Mock.Of<ILibraryManager>(),
            Mock.Of<IFileSystem>(),
            NullLoggerFactory.Instance,
            new NamingOptions(),
            Mock.Of<ILyricManager>(),
            Mock.Of<IMediaAttachmentRepository>(),
            Mock.Of<IMediaStreamRepository>());
    }

    [Fact]
    public async Task FetchAsync_AudioBook_PreservesChapterImagesAtMatchingStartTimes()
    {
        var mockBook = new Mock<AudioBook> { CallBase = true };
        mockBook.Setup(b => b.GetInternalMetadataPath()).Returns("/metadata/book");
        var book = mockBook.Object;
        book.Id = Guid.NewGuid();
        book.Path = "/books/book.m4b";
        book.IsLocked = true;
        var modified = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        _chapterManager.Setup(m => m.GetChapters(book.Id)).Returns(
        [
            new ChapterInfo { StartPositionTicks = 0, ImagePath = "removed.jpg" },
            new ChapterInfo { StartPositionTicks = 20, Name = "Old title", ImagePath = "middle.jpg", ImageDateModified = modified }
        ]);
        _mediaEncoder.Setup(m => m.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MediaBrowser.Model.MediaInfo.MediaInfo
            {
                Chapters =
                [
                    new ChapterInfo { StartPositionTicks = 10 },
                    new ChapterInfo { StartPositionTicks = 15 },
                    new ChapterInfo { StartPositionTicks = 20, Name = "New title" }
                ]
            });
        IReadOnlyList<ChapterInfo> saved = [];
        _chapterManager.Setup(m => m.SaveChapters(book, It.IsAny<IReadOnlyList<ChapterInfo>>()))
            .Callback<BaseItem, IReadOnlyList<ChapterInfo>>((_, chapters) => saved = chapters);

        var directoryService = new Mock<IDirectoryService>();
        directoryService.Setup(d => d.GetFilePaths(It.IsAny<string>(), false)).Returns(Array.Empty<string>());
        await _probeProvider.FetchAsync(book, new MetadataRefreshOptions(directoryService.Object), TestContext.Current.CancellationToken);

        Assert.Collection(
            saved,
            first => Assert.Null(first.ImagePath),
            second => Assert.Null(second.ImagePath),
            last =>
            {
                Assert.Equal("New title", last.Name);
                Assert.Equal("middle.jpg", last.ImagePath);
                Assert.Equal(modified, last.ImageDateModified);
            });
    }

    [Fact]
    public void HasChanged_NeverProbedVideo_ReturnsTrue()
    {
        // A probe that threw leaves the item like this while the refresh is stamped as done, and the
        // file's modification time never changes afterwards, so nothing else would ask for a retry.
        var item = new Episode { Path = "/media/show/S01E01.mkv" };

        Assert.True(_probeProvider.HasChanged(item, Mock.Of<IDirectoryService>()));
    }

    [Fact]
    public void HasChanged_NeverProbedAudio_ReturnsTrue()
    {
        var item = new Audio { Path = "/media/music/track.flac" };

        Assert.True(_probeProvider.HasChanged(item, Mock.Of<IDirectoryService>()));
    }

    [Theory]
    [InlineData(12345L, null)]
    [InlineData(null, 2480000)]
    [InlineData(12345L, 2480000)]
    public void HasChanged_ProbedVideo_ReturnsFalse(long? runTimeTicks, int? totalBitrate)
    {
        var item = new Episode
        {
            Path = "/media/show/S01E01.mkv",
            RunTimeTicks = runTimeTicks,
            TotalBitrate = totalBitrate
        };

        Assert.False(_probeProvider.HasChanged(item, Mock.Of<IDirectoryService>()));
    }

    [Fact]
    public void HasChanged_VirtualItemWithoutMediaInfo_ReturnsFalse()
    {
        var item = new Episode { Path = "/media/show/S01E01.mkv", IsVirtualItem = true };

        Assert.False(_probeProvider.HasChanged(item, Mock.Of<IDirectoryService>()));
    }

    [Fact]
    public void HasChanged_PlaceHolderWithoutMediaInfo_ReturnsFalse()
    {
        var item = new Episode { Path = "/media/show/S01E01.disc", IsPlaceHolder = true };

        Assert.False(_probeProvider.HasChanged(item, Mock.Of<IDirectoryService>()));
    }

    [Fact]
    public void HasChanged_ShortcutWithoutMediaInfo_ReturnsFalse()
    {
        // A .strm is only probed when remote content probing is enabled, so an empty one is expected.
        var item = new Episode { Path = "/media/show/S01E01.strm", IsShortcut = true };

        Assert.False(_probeProvider.HasChanged(item, Mock.Of<IDirectoryService>()));
    }
}
