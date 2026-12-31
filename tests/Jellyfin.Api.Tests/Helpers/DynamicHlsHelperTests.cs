using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AutoFixture;
using AutoFixture.AutoMoq;
using Jellyfin.Api.Helpers;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Streaming;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit;

namespace Jellyfin.Api.Tests.Helpers
{
    public static class DynamicHlsHelperTests
    {
        [Fact]
        public static async Task GetMasterHlsPlaylist_CopiedHdrVariant_UsesSourceAverageBandwidth()
        {
            var fixture = new Fixture().Customize(new AutoMoqCustomization());
            var item = new Video { Id = Guid.NewGuid() };
            var source = new MediaSourceInfo
            {
                Id = item.Id.ToString("N"),
                Path = Path.Combine(Path.GetTempPath(), "hdr.mkv"),
                Container = "mkv",
                Protocol = MediaProtocol.File,
                RunTimeTicks = TimeSpan.FromMinutes(2).Ticks,
                MediaStreams =
                [
                    new MediaStream
                    {
                        Type = MediaStreamType.Video,
                        Codec = "hevc",
                        Profile = "Main 10",
                        ColorTransfer = "smpte2084",
                        Index = 0,
                        BitDepth = 10,
                        BitRate = 24_000_000,
                        Width = 3840,
                        Height = 2160
                    },
                    new MediaStream { Type = MediaStreamType.Audio, Codec = "eac3", Index = 1, Channels = 6, SampleRate = 48000, BitRate = 768_000 }
                ]
            };
            var library = new Mock<ILibraryManager>();
            library.Setup(x => x.GetItemById<BaseItem>(item.Id)).Returns(item);
            fixture.Inject(library.Object);
            var sources = new Mock<IMediaSourceManager>();
            sources.Setup(x => x.GetPlaybackMediaSources(item, null, false, false, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new[] { source });
            fixture.Inject(sources.Object);
            var configuration = new Mock<IServerConfigurationManager>();
            configuration.Setup(x => x.GetConfiguration("encoding"))
                .Returns(new EncodingOptions { TranscodingTempPath = Path.GetTempPath() });
            configuration.SetupGet(x => x.CommonApplicationPaths).Returns(Mock.Of<IApplicationPaths>());
            fixture.Inject(configuration.Object);
            var context = new DefaultHttpContext();
            context.Request.Path = $"/Videos/{item.Id}/master.m3u8";
            fixture.Inject<IHttpContextAccessor>(new HttpContextAccessor { HttpContext = context });

            var result = await fixture.Create<DynamicHlsHelper>().GetMasterHlsPlaylist(
                TranscodingJobType.Hls,
                new VideoRequestDto
                {
                    Id = item.Id,
                    VideoCodec = "h264,hevc",
                    AudioCodec = "eac3",
                    Container = "mp4",
                    SegmentContainer = "mp4",
                    AllowVideoStreamCopy = true,
                    AllowAudioStreamCopy = true,
                    VideoBitRate = 40_000_000,
                    AudioBitRate = 768_000
                },
                enableAdaptiveBitrateStreaming: false);

            var playlist = Encoding.UTF8.GetString(Assert.IsType<FileContentResult>(result).FileContents);
            var lines = playlist.Split(Environment.NewLine);
            var hdrVariant = Assert.Single(lines, line => line.Contains("VIDEO-RANGE=PQ", StringComparison.Ordinal));
            var sdrVariant = Assert.Single(lines, line => line.Contains("VIDEO-RANGE=SDR", StringComparison.Ordinal));
            Assert.StartsWith("#EXT-X-STREAM-INF:BANDWIDTH=40640000,AVERAGE-BANDWIDTH=24768000,", hdrVariant, StringComparison.Ordinal);
            Assert.StartsWith("#EXT-X-STREAM-INF:BANDWIDTH=40640000,AVERAGE-BANDWIDTH=40640000,", sdrVariant, StringComparison.Ordinal);
        }

        [Theory]
        [MemberData(nameof(GetVttTimestampMapMpegts_Success_TestData))]
        public static void GetVttTimestampMapMpegts_Success(string? segmentContainer, long expected)
        {
            Assert.Equal(expected, DynamicHlsHelper.GetVttTimestampMapMpegts(segmentContainer));
        }

        public static TheoryData<string?, long> GetVttTimestampMapMpegts_Success_TestData()
        {
            var data = new TheoryData<string?, long>();
            data.Add(null, 900000);
            data.Add(string.Empty, 900000);
            data.Add("ts", 900000);
            data.Add("mp4", 0);
            data.Add("MP4", 0);
            return data;
        }
    }
}
