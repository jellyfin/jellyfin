using System;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Streaming;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using Moq;
using Xunit;

using IConfiguration = Microsoft.Extensions.Configuration.IConfiguration;

namespace Jellyfin.Controller.Tests.MediaEncoding;

public class EncodingHelperStreamCopyTests
{
    [Fact]
    public void TryStreamCopy_BurnInWithInferredCopy_EncodesVideo()
    {
        var state = CreateState(burnInSubtitles: true);

        CreateHelper().TryStreamCopy(state, new EncodingOptions());

        Assert.Equal("h264", state.OutputVideoCodec);
    }

    [Fact]
    public void TryStreamCopy_NoBurnIn_KeepsCopy()
    {
        var state = CreateState(burnInSubtitles: false);

        CreateHelper().TryStreamCopy(state, new EncodingOptions());

        Assert.Equal("copy", state.OutputVideoCodec);
    }

    [Fact]
    public void TryStreamCopy_BurnInWithoutTranscodingPermission_KeepsCopy()
    {
        var state = CreateState(burnInSubtitles: true);
        state.User = new User("user", "auth", "reset");
        state.User.SetPermission(PermissionKind.EnableVideoPlaybackTranscoding, false);

        CreateHelper().TryStreamCopy(state, new EncodingOptions());

        Assert.Equal("copy", state.OutputVideoCodec);
    }

    private static EncodingJobInfo CreateState(bool burnInSubtitles)
    {
        var video = new MediaStream
        {
            Type = MediaStreamType.Video,
            Codec = "h264",
            Width = 1920,
            Height = 1080,
            Index = 0
        };
        var subtitle = new MediaStream
        {
            Type = MediaStreamType.Subtitle,
            Codec = "ass",
            Index = 1
        };

        return new EncodingJobInfo(TranscodingJobType.Hls)
        {
            VideoStream = video,
            SubtitleStream = burnInSubtitles ? subtitle : null,
            SubtitleDeliveryMethod = burnInSubtitles ? SubtitleDeliveryMethod.Encode : SubtitleDeliveryMethod.External,
            MediaSource = new MediaSourceInfo { Container = "mkv", MediaStreams = [video, subtitle] },
            BaseRequest = new VideoRequestDto
            {
                AllowVideoStreamCopy = true,
                SubtitleStreamIndex = burnInSubtitles ? 1 : null,
                SubtitleMethod = burnInSubtitles ? SubtitleDeliveryMethod.Encode : SubtitleDeliveryMethod.External
            },
            OutputVideoCodec = "copy",
            IsVideoRequest = true,
            IsInputVideo = true
        };
    }

    private static EncodingHelper CreateHelper()
    {
        var encoder = new Mock<IMediaEncoder>();
        encoder.SetupGet(x => x.EncoderVersion).Returns(new Version(8, 1));

        return new EncodingHelper(
            Mock.Of<IApplicationPaths>(),
            encoder.Object,
            Mock.Of<ISubtitleEncoder>(),
            Mock.Of<IConfiguration>(),
            Mock.Of<IConfigurationManager>(),
            Mock.Of<IPathManager>());
    }
}
