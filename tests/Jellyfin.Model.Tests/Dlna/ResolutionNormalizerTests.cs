using MediaBrowser.Model.Dlna;
using Xunit;

namespace Jellyfin.Model.Tests.Dlna;

public class ResolutionNormalizerTests
{
    [Theory]
    [InlineData(0f)]
    [InlineData(-1f)]
    public void Normalize_InvalidFps_UsesReferenceFps(float targetFps)
    {
        var expected = ResolutionNormalizer.Normalize(null, 3000000, 3000000, 1920, 1080, null);
        var actual = ResolutionNormalizer.Normalize(null, 3000000, 3000000, 1920, 1080, targetFps);

        Assert.Equal(expected.MaxWidth, actual.MaxWidth);
        Assert.Equal(expected.MaxHeight, actual.MaxHeight);
    }

    [Fact]
    public void Normalize_LowFpsHighBitrate_KeepsRequestedResolution()
    {
        var actual = ResolutionNormalizer.Normalize(null, 80000000, 80000000, 1920, 1080, 1f);

        Assert.Equal(1920, actual.MaxWidth);
        Assert.Equal(1080, actual.MaxHeight);
    }
}
