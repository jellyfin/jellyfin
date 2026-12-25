using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Common;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.MediaEncoding.Encoder;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

using IConfiguration = Microsoft.Extensions.Configuration.IConfiguration;

namespace Jellyfin.MediaEncoding.Tests.Encoder;

public class ChapterImageTests
{
    [Fact]
    public void HardwareDecoding_IsOptIn()
    {
        Assert.False(new LibraryOptions().EnableChapterImageHardwareAcceleration);
    }

    [Theory]
    [InlineData(HardwareAccelerationType.qsv, true)]
    [InlineData(HardwareAccelerationType.qsv, false)]
    [InlineData(HardwareAccelerationType.vaapi, true)]
    [InlineData(HardwareAccelerationType.nvenc, true)]
    [InlineData(HardwareAccelerationType.amf, true)]
    [InlineData(HardwareAccelerationType.videotoolbox, true)]
    [InlineData(HardwareAccelerationType.rkmpp, true)]
    [InlineData(HardwareAccelerationType.none, true)]
    public void ImageDecoder_UsesConfiguredBackendWithSoftwareFrames(HardwareAccelerationType type, bool native)
    {
        var options = new EncodingOptions
        {
            HardwareAccelerationType = type,
            HardwareDecodingCodecs = ["h264"],
            EnableHardwareEncoding = false,
            PreferSystemNativeHwDecoder = native,
            EnableEnhancedNvdecDecoder = true
        };
        var stream = new MediaStream { Codec = "h264", PixelFormat = "yuv420p", Width = 1920, Height = 1080, Rotation = 90 };
        var args = CreateHelper().GetImageDecoderArguments(new MediaSourceInfo(), stream, options);
        var expected = type switch
        {
            HardwareAccelerationType.qsv when OperatingSystem.IsLinux() => native ? "vaapi" : "qsv",
            HardwareAccelerationType.qsv when OperatingSystem.IsWindows() => native ? "d3d11va" : "qsv",
            HardwareAccelerationType.vaapi when OperatingSystem.IsLinux() => "vaapi",
            HardwareAccelerationType.nvenc when OperatingSystem.IsLinux() || OperatingSystem.IsWindows() => "cuda",
            HardwareAccelerationType.amf when OperatingSystem.IsWindows() => "d3d11va",
            HardwareAccelerationType.videotoolbox when OperatingSystem.IsMacOS() => "videotoolbox",
            HardwareAccelerationType.rkmpp when OperatingSystem.IsLinux() => "rkmpp",
            _ => null
        };

        if (expected is null)
        {
            Assert.Empty(args);
            return;
        }

        Assert.Contains("-hwaccel " + expected, args, StringComparison.Ordinal);
        Assert.EndsWith("-hwaccel_output_format nv12", args, StringComparison.Ordinal);
        Assert.Equal(2, args.Split("-hwaccel_output_format", StringSplitOptions.None).Length);
        Assert.DoesNotContain("-noautorotate", args, StringComparison.Ordinal);
        Assert.DoesNotContain("+unsafe_output", args, StringComparison.Ordinal);
        Assert.DoesNotContain("-afbc", args, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HardwareAccelerationType.qsv, "hevc_qsv")]
    [InlineData(HardwareAccelerationType.nvenc, "hevc_cuvid")]
    public void ImageDecoder_PreservesDolbyVisionMetadata(HardwareAccelerationType type, string decoder)
    {
        var options = new EncodingOptions
        {
            HardwareAccelerationType = type,
            HardwareDecodingCodecs = ["hevc"],
            PreferSystemNativeHwDecoder = false,
            EnableEnhancedNvdecDecoder = false
        };
        var stream = new MediaStream
        {
            Type = MediaStreamType.Video,
            Index = 1,
            Codec = "hevc",
            PixelFormat = "yuv420p10le",
            DvProfile = 5,
            RpuPresentFlag = 1,
            BlPresentFlag = 1,
            DvBlSignalCompatibilityId = 0
        };
        var helper = CreateHelper();
        var source = new MediaSourceInfo();
        Assert.Equal(VideoRangeType.DOVI, stream.VideoRangeType);
        Assert.Empty(helper.GetImageDecoderArguments(source, stream, options));

        if (OperatingSystem.IsLinux() || OperatingSystem.IsWindows())
        {
            stream.DvProfile = 8;
            stream.DvBlSignalCompatibilityId = 1;
            stream.ColorTransfer = "smpte2084";
            stream.ColorSpace = "bt2020nc";
            stream.ColorPrimaries = "bt2020";
            Assert.Equal(VideoRangeType.DOVIWithHDR10, stream.VideoRangeType);
            Assert.Contains("-c:1 " + decoder, helper.GetImageDecoderArguments(source, stream, options), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("hevc", true)]
    [InlineData("hevc", false)]
    [InlineData("vp9", true)]
    public void ImageDecoder_UsesConfiguredDeviceAndTenBitFrames(string codec, bool native)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows())
        {
            return;
        }

        var options = new EncodingOptions
        {
            HardwareAccelerationType = HardwareAccelerationType.qsv,
            HardwareDecodingCodecs = [codec],
            PreferSystemNativeHwDecoder = native,
            QsvDevice = OperatingSystem.IsLinux() ? "/dev/null" : "0"
        };
        var stream = new MediaStream { Codec = codec, PixelFormat = "yuv420p10le" };
        var args = CreateHelper().GetImageDecoderArguments(new MediaSourceInfo(), stream, options);
        Assert.EndsWith("-hwaccel_output_format p010le", args, StringComparison.Ordinal);
        if (OperatingSystem.IsLinux())
        {
            Assert.Contains(options.QsvDevice, args, StringComparison.Ordinal);
        }

        if (!native)
        {
            Assert.Contains("-c:0 " + codec + "_qsv", args, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("hevc", "yuv420p10le", false, true)]
    [InlineData("hevc", "yuv420p10le", true, false)]
    [InlineData("h264", "yuv420p10le", true, true)]
    [InlineData("hevc", "yuv444p10le", true, true)]
    [InlineData("vp9", "yuv420p", true, true)]
    public void ImageDecoder_SkipsDisabledOrUnavailableDecoders(string codec, string format, bool tenBit, bool available)
    {
        var stream = new MediaStream { Codec = codec, PixelFormat = format };
        var options = new EncodingOptions
        {
            HardwareAccelerationType = HardwareAccelerationType.qsv,
            HardwareDecodingCodecs = ["h264", "hevc"],
            EnableDecodingColorDepth10Hevc = tenBit
        };
        Assert.Empty(CreateHelper(available).GetImageDecoderArguments(new MediaSourceInfo(), stream, options));
    }

    [Fact]
    public void ImageDecoder_DoesNotChangePlaybackSurfaces()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows())
        {
            return;
        }

        var helper = CreateHelper();
        var options = new EncodingOptions
        {
            HardwareAccelerationType = HardwareAccelerationType.nvenc,
            HardwareDecodingCodecs = ["h264"],
            EnableEnhancedNvdecDecoder = true
        };
        var source = new MediaSourceInfo { VideoType = VideoType.VideoFile };
        var stream = new MediaStream { Codec = "h264", PixelFormat = "yuv420p" };
        var playback = new EncodingJobInfo(TranscodingJobType.Progressive)
        {
            MediaSource = source,
            VideoType = VideoType.VideoFile,
            VideoStream = stream,
            IsVideoRequest = true,
            BaseRequest = new BaseEncodingJobOptions(),
            OutputVideoCodec = "h264"
        };

        Assert.Contains("-hwaccel_output_format nv12", helper.GetImageDecoderArguments(source, stream, options), StringComparison.Ordinal);
        Assert.Contains("-hwaccel_output_format cuda", helper.GetInputVideoHwaccelArgs(playback, options), StringComparison.Ordinal);
    }

    [Fact]
    public void ImageDecoder_SkipsRockchipTenBitFramesThatCannotBeDownloaded()
    {
        var options = new EncodingOptions
        {
            HardwareAccelerationType = HardwareAccelerationType.rkmpp,
            HardwareDecodingCodecs = ["hevc"]
        };
        var stream = new MediaStream { Codec = "hevc", PixelFormat = "yuv420p10le", Width = 1920, Height = 1080 };
        Assert.Empty(CreateHelper().GetImageDecoderArguments(new MediaSourceInfo(), stream, options));
    }

    [Fact]
    public async Task ChapterExtraction_RetriesOnSameTrackAndLimitsFailuresToOnePerVideo()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows())
        {
            return;
        }

        using var encoder = new TestEncoder();
        var state = new ChapterImageExtractionState(CreateHelper());
        var token = TestContext.Current.CancellationToken;
        for (var i = 0; i < 3; i++)
        {
            await encoder.ExtractChapter(state, token);
        }

        Assert.True(state.HardwareFailed);
        Assert.Equal(4, encoder.Calls.Count);
        Assert.Contains("-c:1 h264_qsv", encoder.Calls[0], StringComparison.Ordinal);
        Assert.All(encoder.Calls, args => Assert.Contains("-map 0:1 ", args, StringComparison.Ordinal));
        Assert.All(encoder.Calls.GetRange(1, 3), args => Assert.DoesNotContain("-hwaccel", args, StringComparison.Ordinal));

        await encoder.ExtractChapter(new ChapterImageExtractionState(state.EncodingHelper), token);
        Assert.Equal(6, encoder.Calls.Count);
        Assert.Contains("-c:1 h264_qsv", encoder.Calls[4], StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChapterExtraction_CancellationStopsBeforeSoftwareRetry()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows())
        {
            return;
        }

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var encoder = new TestEncoder { OnHardwareAttempt = cancellation.Cancel };
        var state = new ChapterImageExtractionState(CreateHelper());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => encoder.ExtractChapter(state, cancellation.Token));
        Assert.False(state.HardwareFailed);
        Assert.Single(encoder.Calls);
    }

    [Fact]
    public async Task ChapterExtraction_SoftwareFailurePropagatesAfterBothMappedRetries()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows())
        {
            return;
        }

        using var encoder = new TestEncoder { FailSoftware = true };
        var state = new ChapterImageExtractionState(CreateHelper());
        var error = await Assert.ThrowsAsync<FfmpegException>(() => encoder.ExtractChapter(state, TestContext.Current.CancellationToken));
        Assert.Equal("Software failed", error.Message);
        Assert.Equal(3, encoder.Calls.Count);
        Assert.All(encoder.Calls, args => Assert.Contains("-map 0:1 ", args, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ChapterExtraction_SkippedDecoderIsNotAFailure()
    {
        using var encoder = new TestEncoder();
        var state = new ChapterImageExtractionState(CreateHelper(false));
        await encoder.ExtractChapter(state, TestContext.Current.CancellationToken);
        Assert.False(state.HardwareFailed);
        Assert.DoesNotContain("-hwaccel", Assert.Single(encoder.Calls), StringComparison.Ordinal);
    }

    private static EncodingHelper CreateHelper(bool available = true)
    {
        var encoder = new Mock<IMediaEncoder>();
        encoder.Setup(e => e.SupportsHwaccel(It.IsAny<string>())).Returns(available);
        encoder.Setup(e => e.SupportsDecoder(It.IsAny<string>())).Returns(available);
        encoder.Setup(e => e.SupportsFilter(It.IsAny<string>())).Returns(available);
        encoder.Setup(e => e.SupportsFilterWithOption(It.IsAny<FilterOptionType>())).Returns(available);
        encoder.SetupGet(e => e.IsVaapiDeviceInteliHD).Returns(available);
        encoder.SetupGet(e => e.EncoderVersion).Returns(new Version(7, 1, 1));
        return new EncodingHelper(
            Mock.Of<IApplicationPaths>(),
            encoder.Object,
            Mock.Of<ISubtitleEncoder>(),
            Mock.Of<IConfiguration>(),
            Mock.Of<IConfigurationManager>(),
            Mock.Of<IPathManager>());
    }

    private sealed class TestEncoder : MediaEncoder
    {
        public TestEncoder()
            : this(new Mock<IServerConfigurationManager>())
        {
        }

        private TestEncoder(Mock<IServerConfigurationManager> config)
            : base(Mock.Of<ILogger<MediaEncoder>>(), config.Object, Mock.Of<IFileSystem>(), Mock.Of<IBlurayExaminer>(), Mock.Of<ILocalizationManager>(), new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(), config.Object)
        {
            config.SetupGet(c => c.Configuration).Returns(new ServerConfiguration());
            config.SetupGet(c => c.ApplicationPaths.TempDirectory).Returns(Path.GetTempPath());
            config.Setup(c => c.GetConfiguration("encoding")).Returns(new EncodingOptions
            {
                HardwareAccelerationType = HardwareAccelerationType.qsv,
                HardwareDecodingCodecs = ["h264"],
                PreferSystemNativeHwDecoder = false
            });
        }

        public List<string> Calls { get; } = new();

        public Action? OnHardwareAttempt { get; init; }

        public bool FailSoftware { get; init; }

        public Task<string> ExtractChapter(ChapterImageExtractionState state, CancellationToken token)
        {
            var source = new MediaSourceInfo { VideoType = VideoType.VideoFile, Protocol = MediaProtocol.File };
            var stream = new MediaStream { Index = 1, Type = MediaStreamType.Video, Codec = "h264", PixelFormat = "yuv420p" };
            return ExtractVideoImage("video.mkv", "mkv", source, stream, null, TimeSpan.FromSeconds(15), state, token);
        }

        internal override Task<string> RunImageExtraction(string inputPath, string tempExtractPath, string args, bool enableHdrExtraction, CancellationToken cancellationToken)
        {
            Calls.Add(args);
            if (args.Contains("-hwaccel", StringComparison.Ordinal))
            {
                OnHardwareAttempt?.Invoke();
                throw new FfmpegException("Hardware failed");
            }

            return FailSoftware ? throw new FfmpegException("Software failed") : Task.FromResult(tempExtractPath);
        }
    }
}
