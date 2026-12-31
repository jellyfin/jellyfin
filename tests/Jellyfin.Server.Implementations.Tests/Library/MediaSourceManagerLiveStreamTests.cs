using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AutoFixture;
using AutoFixture.AutoMoq;
using Emby.Server.Implementations.Library;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Library;

public sealed class MediaSourceManagerLiveStreamTests : IDisposable
{
    private readonly string _cachePath = Path.Combine(Path.GetTempPath(), "jellyfin-test-" + Guid.NewGuid().ToString("N"));
    private readonly Mock<IMediaEncoder> _mediaEncoder = new();
    private readonly MediaSourceManager _mediaSourceManager;

    public MediaSourceManagerLiveStreamTests()
    {
        _mediaEncoder.Setup(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MediaInfo
            {
                MediaStreams = [new MediaStream { Index = 0, Type = MediaStreamType.Video, Codec = "h264", Width = 1920, Height = 1080 }]
            });

        var appPaths = new Mock<IServerApplicationPaths>();
        appPaths.SetupGet(p => p.CachePath).Returns(_cachePath);

        IFixture fixture = new Fixture().Customize(new AutoMoqCustomization { ConfigureMembers = true });
        fixture.Inject(_mediaEncoder.Object);
        fixture.Inject<IApplicationPaths>(appPaths.Object);
        _mediaSourceManager = fixture.Create<MediaSourceManager>();
    }

    [Fact]
    public async Task OpenLiveStreamInternal_RemoteStream_ProbesImmediately()
    {
        var request = SetupLiveStream(MediaProtocol.Http, isBufferedToFile: false);

        var task = _mediaSourceManager.OpenLiveStreamInternal(request, TestContext.Current.CancellationToken);

        // Everything up to the probe completes synchronously unless there is a delay.
        VerifyProbed(Times.Once());
        await task;
    }

    [Theory]
    [InlineData(MediaProtocol.Http, true)]
    [InlineData(MediaProtocol.File, false)]
    public async Task OpenLiveStreamInternal_GrowingLocalFile_WaitsBeforeProbing(MediaProtocol protocol, bool isBufferedToFile)
    {
        var request = SetupLiveStream(protocol, isBufferedToFile);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var task = _mediaSourceManager.OpenLiveStreamInternal(request, cts.Token);

        VerifyProbed(Times.Never());
        Assert.False(task.IsCompleted);

        // End the delay early. A failed probe is logged and the stream is still returned.
        await cts.CancelAsync();
        await task;
        VerifyProbed(Times.Never());
    }

    public void Dispose()
    {
        _mediaSourceManager.Dispose();
        if (Directory.Exists(_cachePath))
        {
            Directory.Delete(_cachePath, true);
        }
    }

    private void VerifyProbed(Times times)
        => _mediaEncoder.Verify(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>()), times);

    private LiveStreamRequest SetupLiveStream(MediaProtocol protocol, bool isBufferedToFile)
    {
        var liveStream = new Mock<ILiveStream>();
        if (isBufferedToFile)
        {
            liveStream.As<IDirectStreamProvider>();
        }

        liveStream.SetupProperty(s => s.MediaSource, new MediaSourceInfo
        {
            Id = "source",
            Protocol = protocol,
            Path = protocol == MediaProtocol.File ? "/tmp/stream.ts" : "http://localhost/stream",
            LiveStreamId = "stream",
            SupportsProbing = true,
            MediaStreams = []
        });

        var provider = new Mock<IMediaSourceProvider>();
        provider.Setup(p => p.OpenMediaSource(It.IsAny<string>(), It.IsAny<List<ILiveStream>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(liveStream.Object);
        _mediaSourceManager.AddParts([provider.Object]);

        var providerId = provider.Object.GetType().FullName!.GetMD5().ToString("N", CultureInfo.InvariantCulture);
        return new LiveStreamRequest { OpenToken = providerId + "_channel" };
    }
}
