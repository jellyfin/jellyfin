using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.LiveTv.Guide;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.LiveTv.Tests.Guide;

public sealed class GuideManagerTests : IDisposable
{
    private const string ImageUrl = "https://json.schedulesdirect.org/20141201/image/assets/p1_b.jpg?token=abc";
    private const string ImageNotFoundBody = "{\"response\":\"IMAGE_NOT_FOUND\",\"code\":5000,\"message\":\"test\"}";

    private readonly ILibraryManager? _previousLibraryManager = BaseItem.LibraryManager;
    private readonly Mock<IItemRepository> _itemRepo = new();
    private readonly Mock<ILibraryManager> _libraryManager = new();
    private readonly Mock<ILiveTvManager> _liveTvManager = new();
    private readonly Mock<ISchedulesDirectService> _schedulesDirect = new();

    public GuideManagerTests()
    {
        // UpdateToRepositoryAsync goes through the static.
        BaseItem.LibraryManager = _libraryManager.Object;
    }

    public void Dispose()
    {
        BaseItem.LibraryManager = _previousLibraryManager!;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1000)]
    [InlineData(1001)]
    public void CleanDatabase_DeletesOnlyExpiredProgramsInBoundedBatches(int expiredCount)
    {
        var current = Guid.NewGuid();
        var missing = Guid.NewGuid();
        var expired = Enumerable.Range(0, expiredCount).Select(_ => Guid.NewGuid()).ToArray();
        _itemRepo.Setup(r => r.GetItemIdsList(It.Is<InternalItemsQuery>(q => q.IncludeItemTypes.Single() == BaseItemKind.LiveTvProgram)))
            .Returns([.. expired, Guid.Empty, missing, current]);
        _libraryManager.Setup(l => l.GetItemById(It.IsAny<Guid>())).Returns((Guid id) => new LiveTvProgram { Id = id });
        _libraryManager.Setup(l => l.GetItemById(missing)).Returns((BaseItem?)null);
        var batches = new List<Guid[]>();
        _libraryManager.Setup(l => l.DeleteItemsUnsafeFast(It.IsAny<IReadOnlyCollection<BaseItem>>(), false))
            .Callback<IReadOnlyCollection<BaseItem>, bool>((items, _) => batches.Add(items.Select(item => item.Id).ToArray()));

        CreateGuideManager().CleanDatabase([current], BaseItemKind.LiveTvProgram, Mock.Of<IProgress<double>>(), TestContext.Current.CancellationToken);

        Assert.Equal(expired.Chunk(1000), batches);
        _libraryManager.Verify(l => l.GetItemById(current), Times.Never);
        _libraryManager.Verify(l => l.GetItemById(Guid.Empty), Times.Never);
        _libraryManager.Verify(l => l.DeleteItem(It.IsAny<BaseItem>(), It.IsAny<DeleteOptions>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public void CleanDatabase_CancellationDiscardsPendingPrograms()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var program = CreateProgram();
        _itemRepo.Setup(r => r.GetItemIdsList(It.IsAny<InternalItemsQuery>())).Returns([program.Id]);
        _libraryManager.Setup(l => l.GetItemById(program.Id)).Callback(cancellation.Cancel).Returns(program);

        Assert.Throws<OperationCanceledException>(() =>
            CreateGuideManager().CleanDatabase([], BaseItemKind.LiveTvProgram, Mock.Of<IProgress<double>>(), cancellation.Token));

        _libraryManager.Verify(l => l.DeleteItemsUnsafeFast(It.IsAny<IReadOnlyCollection<BaseItem>>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task RefreshGuide_DeletesChannelsIndividually()
    {
        var channel = new LiveTvChannel { Id = Guid.NewGuid() };
        _liveTvManager.SetupGet(m => m.Services).Returns([]);
        _itemRepo.Setup(r => r.GetItemIdsList(It.Is<InternalItemsQuery>(q => q.IncludeItemTypes.Single() == BaseItemKind.LiveTvChannel)))
            .Returns([channel.Id]);
        _itemRepo.Setup(r => r.GetItemIdsList(It.Is<InternalItemsQuery>(q => q.IncludeItemTypes.Single() == BaseItemKind.LiveTvProgram)))
            .Returns([]);
        _libraryManager.Setup(l => l.GetItemById(channel.Id)).Returns(channel);

        await CreateGuideManager().RefreshGuide(Mock.Of<IProgress<double>>(), TestContext.Current.CancellationToken);

        _libraryManager.Verify(l => l.DeleteItem(channel, It.Is<DeleteOptions>(o => !o.DeleteFileLocation && !o.DeleteFromExternalProvider), false), Times.Once);
        _libraryManager.Verify(l => l.DeleteItemsUnsafeFast(It.IsAny<IReadOnlyCollection<BaseItem>>(), It.IsAny<bool>()), Times.Never);
    }

    [Fact]
    public async Task RefreshGuide_ServiceFailed_SkipsCleanup()
    {
        var service = new Mock<ILiveTvService>();
        service.Setup(s => s.GetChannelsAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException());
        _liveTvManager.SetupGet(m => m.Services).Returns([service.Object]);

        await CreateGuideManager().RefreshGuide(Mock.Of<IProgress<double>>(), TestContext.Current.CancellationToken);

        _itemRepo.Verify(r => r.GetItemIdsList(It.IsAny<InternalItemsQuery>()), Times.Never);
    }

    [Fact]
    public async Task PreCacheImages_ImageNotFound_ReportsTheBodyAndRemovesTheImage()
    {
        var program = CreateProgram();
        _schedulesDirect.Setup(s => s.CanDownloadImage(ImageUrl)).Returns(true);
        _schedulesDirect.Setup(s => s.ReportImageDownloadFailure(ImageUrl, HttpStatusCode.NotFound, ImageNotFoundBody))
            .Returns(ImageDownloadFailureAction.RemoveImage);

        // ConvertImageToLocal wraps the rejection, which is the only place the SD error body survives.
        _libraryManager.Setup(l => l.ConvertImageToLocal(program, It.IsAny<ItemImageInfo>(), 0, false))
            .ThrowsAsync(new InvalidOperationException(
                "test",
                new HttpResponseBodyException("test", HttpStatusCode.NotFound, ImageNotFoundBody)));

        await CreateGuideManager().PreCacheImages([program], DateTime.UtcNow.AddDays(GuideManager.MaxCacheDays));

        _schedulesDirect.Verify(s => s.ReportImageDownloadFailure(ImageUrl, HttpStatusCode.NotFound, ImageNotFoundBody), Times.Once);
        Assert.Empty(program.ImageInfos);
    }

    [Fact]
    public async Task PreCacheImages_ImageBlocked_RemovesItWithoutDownloading()
    {
        // A blocked url left on the program would be fetched from SD when a client displays it.
        var program = CreateProgram();
        _schedulesDirect.Setup(s => s.CanDownloadImage(ImageUrl)).Returns(false);

        await CreateGuideManager().PreCacheImages([program], DateTime.UtcNow.AddDays(GuideManager.MaxCacheDays));

        _libraryManager.Verify(
            l => l.ConvertImageToLocal(It.IsAny<BaseItem>(), It.IsAny<ItemImageInfo>(), It.IsAny<int>(), It.IsAny<bool>()),
            Times.Never);
        Assert.Empty(program.ImageInfos);
    }

    private static LiveTvProgram CreateProgram()
        => new()
        {
            Id = Guid.NewGuid(),
            Name = "Test",
            EndDate = DateTime.UtcNow.AddHours(1),
            ImageInfos = [new ItemImageInfo { Path = ImageUrl, Type = ImageType.Primary }]
        };

    private GuideManager CreateGuideManager()
        => new(
            NullLogger<GuideManager>.Instance,
            Mock.Of<IConfigurationManager>(),
            Mock.Of<IFileSystem>(),
            _itemRepo.Object,
            _libraryManager.Object,
            _liveTvManager.Object,
            Mock.Of<ITunerHostManager>(),
            Mock.Of<IRecordingsManager>(),
            _schedulesDirect.Object,
            null!);
}
