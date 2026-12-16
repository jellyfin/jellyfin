using MediaBrowser.Controller.Configuration;
using MediaBrowser.MediaEncoding.Encoder;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.MediaEncoding.Tests.Encoder;

public class ChapterImageTests
{
    [Fact]
    public void HardwareDecoding_IsOptIn()
    {
        Assert.False(new LibraryOptions().EnableChapterImageHardwareAcceleration);
    }

    [Theory]
    [InlineData(HardwareAccelerationType.qsv, true, "hevc", "yuv420p10le", "-hwaccel vaapi -hwaccel_device /dev/dri/renderD129 -hwaccel_output_format p010le")]
    [InlineData(HardwareAccelerationType.qsv, false, "hevc", "yuv420p10le", "-qsv_device /dev/dri/renderD129 -hwaccel qsv -hwaccel_output_format p010le -c:v hevc_qsv")]
    [InlineData(HardwareAccelerationType.vaapi, true, "h264", "yuv420p", "-hwaccel vaapi -hwaccel_device /dev/dri/renderD128 -hwaccel_output_format nv12")]
    [InlineData(HardwareAccelerationType.none, true, "h264", "yuv420p", "")]
    [InlineData(HardwareAccelerationType.qsv, false, "h264", "yuv420p10le", "")]
    [InlineData(HardwareAccelerationType.qsv, true, "hevc", "yuv444p10le", "")]
    [InlineData(HardwareAccelerationType.qsv, true, "vp9", "yuv420p", "")]
    public void ImageDecoder_RespectsDeviceAndFormat(HardwareAccelerationType type, bool native, string codec, string pixelFormat, string expected)
    {
        using var encoder = CreateEncoder();
        var options = new EncodingOptions
        {
            HardwareAccelerationType = type,
            HardwareDecodingCodecs = ["h264", "hevc"],
            PreferSystemNativeHwDecoder = native,
            QsvDevice = "/dev/dri/renderD129"
        };

        var stream = new MediaStream { Codec = codec, PixelFormat = pixelFormat };
        Assert.Equal(expected, encoder.GetImageDecoderArguments(stream, options));
    }

    [Fact]
    public void ImageDecoder_SkipsDisabledOrUnavailableDecoders()
    {
        using var encoder = CreateEncoder();
        var stream = new MediaStream { Codec = "hevc", PixelFormat = "yuv420p10le" };
        var options = new EncodingOptions { HardwareAccelerationType = HardwareAccelerationType.qsv };
        Assert.Empty(encoder.GetImageDecoderArguments(stream, options));

        options.HardwareDecodingCodecs = ["hevc"];
        options.EnableDecodingColorDepth10Hevc = false;
        Assert.Empty(encoder.GetImageDecoderArguments(stream, options));

        options.EnableDecodingColorDepth10Hevc = true;
        options.PreferSystemNativeHwDecoder = false;
        encoder.SetAvailableDecoders([]);
        Assert.Empty(encoder.GetImageDecoderArguments(stream, options));

        options.PreferSystemNativeHwDecoder = true;
        encoder.SetAvailableHwaccels([]);
        Assert.Empty(encoder.GetImageDecoderArguments(stream, options));
    }

    private static MediaEncoder CreateEncoder()
    {
        var encoder = new MediaEncoder(
            Mock.Of<ILogger<MediaEncoder>>(),
            Mock.Of<IServerConfigurationManager>(),
            Mock.Of<IFileSystem>(),
            Mock.Of<IBlurayExaminer>(),
            Mock.Of<ILocalizationManager>(),
            new ConfigurationBuilder().Build(),
            Mock.Of<IServerConfigurationManager>());
        encoder.SetAvailableHwaccels(["vaapi", "qsv"]);
        encoder.SetAvailableDecoders(["hevc_qsv", "h264_qsv"]);
        return encoder;
    }
}
