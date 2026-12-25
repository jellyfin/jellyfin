using System.Collections.Generic;
using Jellyfin.Api.Helpers;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Streaming;
using MediaBrowser.Model.Dto;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;
using Moq;
using Xunit;

namespace Jellyfin.Api.Tests.Helpers;

public class StreamingHelpersTests
{
    private const string BaseQuery = "?MediaSourceId=abc&VideoCodec=h264&AudioCodec=aac&DeviceId=dev&PlaySessionId=session";

    [Fact]
    public void GetOutputFileName_Progressive_SameSettings_SameName()
    {
        Assert.Equal(
            GetProgressiveName(BaseQuery + "&AudioStreamIndex=1"),
            GetProgressiveName(BaseQuery + "&AudioStreamIndex=1"));
    }

    [Theory]
    [InlineData("&AudioStreamIndex=2")]
    [InlineData("&StartTimeTicks=600000000")]
    [InlineData("&VideoBitrate=4000000")]
    [InlineData("&SubtitleStreamIndex=3")]
    public void GetOutputFileName_Progressive_DifferentSettings_DifferentName(string extra)
    {
        Assert.NotEqual(
            GetProgressiveName(BaseQuery + "&AudioStreamIndex=1"),
            GetProgressiveName(BaseQuery + "&AudioStreamIndex=1" + extra));
    }

    [Fact]
    public void GetOutputFileName_Progressive_ParameterOrderAndNameCase_SameName()
    {
        Assert.Equal(
            GetProgressiveName("?VideoCodec=h264&AudioCodec=aac&AudioStreamIndex=1"),
            GetProgressiveName("?audiostreamindex=1&audioCodec=aac&videocodec=h264"));
    }

    [Fact]
    public void GetOutputFileName_Progressive_ValuesAreDelimitedUnambiguously()
    {
        Assert.NotEqual(
            GetProgressiveName(new Dictionary<string, StringValues> { ["A"] = "1&B=2" }),
            GetProgressiveName(new Dictionary<string, StringValues> { ["A"] = "1", ["B"] = "2" }));
    }

    [Fact]
    public void GetOutputFileName_Hls_IgnoresQuery()
    {
        var state = CreateStreamState(TranscodingJobType.Hls);

        Assert.Equal(
            StreamingHelpers.GetOutputFileName(state, ".m3u8", "dev", "session", TranscodingJobType.Hls, ParseQuery(BaseQuery + "&runtimeTicks=0")),
            StreamingHelpers.GetOutputFileName(state, ".m3u8", "dev", "session", TranscodingJobType.Hls, ParseQuery(BaseQuery + "&runtimeTicks=60000000")));
    }

    [Fact]
    public void GetOutputFileName_UsesLowerCaseExtension()
    {
        Assert.EndsWith(".mkv", GetProgressiveName(BaseQuery, ".MKV"), System.StringComparison.Ordinal);
    }

    private static string GetProgressiveName(string queryString, string extension = ".mkv")
        => GetProgressiveName(ParseQuery(queryString), extension);

    private static string GetProgressiveName(Dictionary<string, StringValues> query, string extension = ".mkv")
        => GetProgressiveName(new QueryCollection(query), extension);

    private static string GetProgressiveName(IQueryCollection query, string extension = ".mkv")
        => StreamingHelpers.GetOutputFileName(
            CreateStreamState(TranscodingJobType.Progressive),
            extension,
            "dev",
            "session",
            TranscodingJobType.Progressive,
            query);

    private static QueryCollection ParseQuery(string queryString)
        => new(Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(queryString));

    private static StreamState CreateStreamState(TranscodingJobType type)
        => new(Mock.Of<IMediaSourceManager>(), type, Mock.Of<ITranscodeManager>())
        {
            MediaSource = new MediaSourceInfo { Path = "/media/movie.mkv" }
        };
}
