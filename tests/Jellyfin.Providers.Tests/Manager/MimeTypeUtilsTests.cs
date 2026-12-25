using MediaBrowser.Providers.Manager;
using Xunit;

namespace Jellyfin.Providers.Tests.Manager
{
    public class MimeTypeUtilsTests
    {
        [Theory]
        [InlineData(null, true)]
        [InlineData("application/octet-stream", true)]
        [InlineData("binary/octet-stream", true)]
        [InlineData("Binary/Octet-Stream", true)]
        [InlineData("image/jpeg", false)]
        [InlineData("text/html", false)]
        public void IsGenericBinary_ReturnsCorrectResult(string? input, bool expectedResult)
        {
            Assert.Equal(expectedResult, MimeTypeUtils.IsGenericBinary(input));
        }
    }
}
