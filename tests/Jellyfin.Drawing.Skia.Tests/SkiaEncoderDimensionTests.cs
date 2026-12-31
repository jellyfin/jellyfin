using System;
using Xunit;

namespace Jellyfin.Drawing.Skia.Tests;

public static class SkiaEncoderDimensionTests
{
    [Theory]
    [InlineData(12000, 9000)] // 108 megapixel phone camera
    [InlineData(16384, 12288)] // 200 megapixel phone camera
    public static void ValidateImageDimensions_PhoneCameraPhoto_IsAccepted(int width, int height)
        => Assert.Null(Record.Exception(() => SkiaEncoder.ValidateImageDimensions("photo.jpg", width, height)));

    [Theory]
    [InlineData(0, 100)]
    [InlineData(100, -1)]
    [InlineData(65535, 65535)]
    [InlineData(int.MaxValue, int.MaxValue)]
    public static void ValidateImageDimensions_InvalidOrHuge_Throws(int width, int height)
        => Assert.Throws<ArgumentException>(() => SkiaEncoder.ValidateImageDimensions("photo.jpg", width, height));
}
