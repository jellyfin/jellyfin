using System.Collections.Generic;
using Jellyfin.LiveTv.IO;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.MediaInfo;
using Xunit;

namespace Jellyfin.LiveTv.Tests.IO;

public class EncodedRecorderTests
{
    private static MediaSourceInfo Source(MediaProtocol protocol, string? userAgent)
        => new()
        {
            Protocol = protocol,
            RequiredHttpHeaders = userAgent is null
                ? new Dictionary<string, string>()
                : new Dictionary<string, string> { ["User-Agent"] = userAgent }
        };

    [Fact]
    public void GetUserAgentArgument_HttpSource_PassesTheUserAgent()
        => Assert.Equal("-user_agent \"Mozilla/5.0 Test\"", EncodedRecorder.GetUserAgentArgument(Source(MediaProtocol.Http, "Mozilla/5.0 Test")));

    [Fact]
    public void GetUserAgentArgument_QuoteInUserAgent_IsEscaped()
        => Assert.Equal("-user_agent \"Agent \\\"1\\\"\"", EncodedRecorder.GetUserAgentArgument(Source(MediaProtocol.Http, "Agent \"1\"")));

    [Theory]
    [InlineData(MediaProtocol.Http, null)]
    [InlineData(MediaProtocol.Http, " ")]
    [InlineData(MediaProtocol.File, "Agent")]
    public void GetUserAgentArgument_NoHttpUserAgent_ReturnsNull(MediaProtocol protocol, string? userAgent)
        => Assert.Null(EncodedRecorder.GetUserAgentArgument(Source(protocol, userAgent)));

    [Fact]
    public void GetUserAgentArgument_NoHeaders_ReturnsNull()
        => Assert.Null(EncodedRecorder.GetUserAgentArgument(new MediaSourceInfo { Protocol = MediaProtocol.Http, RequiredHttpHeaders = null! }));
}
