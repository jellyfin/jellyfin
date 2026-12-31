using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using Jellyfin.Data.Enums;
using Jellyfin.Extensions.Json;
using Jellyfin.Extensions.Json.Converters;
using MediaBrowser.MediaEncoding.Probing;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.MediaEncoding.Tests.Probing
{
    public class ProbeResultNormalizerTests
    {
        private readonly JsonSerializerOptions _jsonOptions;
        private readonly ProbeResultNormalizer _probeResultNormalizer = new ProbeResultNormalizer(new NullLogger<EncoderValidatorTests>(), new Mock<ILocalizationManager>().Object);

        public ProbeResultNormalizerTests()
        {
            _jsonOptions = new JsonSerializerOptions(JsonDefaults.Options);
            _jsonOptions.Converters.Add(new JsonBoolStringConverter());
        }

        [Theory]
        [InlineData("2997/125", 23.976f)]
        [InlineData("1/50", 0.02f)]
        [InlineData("25/1", 25f)]
        [InlineData("120/1", 120f)]
        [InlineData("1704753000/71073479", 23.98578237601117f)]
        [InlineData("0/0", null)]
        [InlineData("1/1000", 0.001f)]
        [InlineData("1/90000", 1.1111111E-05f)]
        [InlineData("1/48000", 2.0833333E-05f)]
        public void GetFrameRate_Success(string value, float? expected)
            => Assert.Equal(expected, ProbeResultNormalizer.GetFrameRate(value));

        [Theory]
        [InlineData("1:1", true)]
        [InlineData("3201:3200", true)]
        [InlineData("1215:1216", true)]
        [InlineData("1001:1000", true)]
        [InlineData("16:15", false)]
        [InlineData("8:9", false)]
        [InlineData("32:27", false)]
        [InlineData("10:11", false)]
        [InlineData("64:45", false)]
        [InlineData("4:3", false)]
        [InlineData("0:1", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void IsNearSquarePixelSar_DetectsCorrectly(string? sar, bool expected)
            => Assert.Equal(expected, ProbeResultNormalizer.IsNearSquarePixelSar(sar));

        [Theory]
        // Lossy codecs, mono/stereo and multichannel.
        [InlineData("aac", null, 2, 192000)]
        [InlineData("mp3", null, 2, 192000)]
        [InlineData("mp2", null, 2, 192000)]
        [InlineData("aac", null, 6, 320000)]
        [InlineData("ac3", null, 2, 192000)]
        [InlineData("eac3", null, 6, 640000)]
        [InlineData("opus", null, 2, 128000)]
        [InlineData("vorbis", null, 6, 320000)]
        [InlineData("wmav2", null, 2, 192000)]
        // DTS: the lossy core (any non-MA profile, or none) is flat and caps at 5.1...
        [InlineData("dts", null, 2, 768000)]
        [InlineData("dts", "DTS", 6, 1509000)]
        [InlineData("dts", "DTS-HD HRA", 8, 1509000)]
        // ...while lossless DTS-HD MA scales per channel like other lossless codecs.
        [InlineData("dts", "DTS-HD MA", 6, 4200000)]
        [InlineData("dts", "DTS-HD MA + DTS:X", 8, 5600000)]
        // Lossless codecs scale per channel.
        [InlineData("flac", null, 2, 960000)]
        [InlineData("flac", null, 6, 2880000)]
        [InlineData("flac", null, 8, 3840000)]
        [InlineData("alac", null, 6, 2880000)]
        [InlineData("truehd", null, 2, 1400000)]
        [InlineData("truehd", null, 6, 4200000)]
        [InlineData("truehd", "Dolby TrueHD + Dolby Atmos", 8, 5600000)]
        // 3-4 channel audio must use the multichannel estimate, not return null.
        [InlineData("aac", null, 3, 320000)]
        [InlineData("ac3", null, 4, 640000)]
        // Codec matching is case-insensitive.
        [InlineData("AAC", null, 2, 192000)]
        // Unknown codec or unknown channel count cannot be estimated.
        [InlineData("pcm_s16le", null, 2, null)]
        [InlineData("aac", null, null, null)]
        public void GetEstimatedAudioBitrate_ReturnsExpected(string codec, string? profile, int? channels, int? expected)
            => Assert.Equal(expected, ProbeResultNormalizer.GetEstimatedAudioBitrate(codec, profile, channels));

        [Fact]
        public void GetMediaInfo_MetaData_Success()
        {
            var bytes = File.ReadAllBytes("Test Data/Probing/video_metadata.json");
            var internalMediaInfoResult = JsonSerializer.Deserialize<InternalMediaInfoResult>(bytes, _jsonOptions);
            MediaInfo res = _probeResultNormalizer.GetMediaInfo(internalMediaInfoResult, VideoType.VideoFile, false, "Test Data/Probing/video_metadata.mkv", MediaProtocol.File);

            Assert.Equal("mkv", res.Container);

            Assert.Equal(3, res.MediaStreams.Count);

            Assert.NotNull(res.VideoStream);
            Assert.Equal("4:3", res.VideoStream.AspectRatio);
            Assert.Equal(25f, res.VideoStream.AverageFrameRate);
            Assert.Equal(8, res.VideoStream.BitDepth);
            // ffprobe reports no per-stream video bitrate here. The container bitrate must not be
            // misreported as the video bitrate, and the other streams' bitrates exceed the container
            // bitrate in this sample, so no sensible video bitrate can be inferred (see #16248).
            Assert.Null(res.VideoStream.BitRate);
            Assert.Equal("h264", res.VideoStream.Codec);
            Assert.Equal("1/50", res.VideoStream.CodecTimeBase);
            Assert.Equal(240, res.VideoStream.Height);
            Assert.Equal(320, res.VideoStream.Width);
            Assert.Equal(0, res.VideoStream.Index);
            Assert.False(res.VideoStream.IsAnamorphic);
            Assert.True(res.VideoStream.IsAVC);
            Assert.True(res.VideoStream.IsDefault);
            Assert.False(res.VideoStream.IsExternal);
            Assert.False(res.VideoStream.IsForced);
            Assert.False(res.VideoStream.IsHearingImpaired);
            Assert.False(res.VideoStream.IsInterlaced);
            Assert.False(res.VideoStream.IsTextSubtitleStream);
            Assert.Equal(13d, res.VideoStream.Level);
            Assert.Equal("4", res.VideoStream.NalLengthSize);
            Assert.Equal("yuv444p", res.VideoStream.PixelFormat);
            Assert.Equal("High 4:4:4 Predictive", res.VideoStream.Profile);
            Assert.Equal(25f, res.VideoStream.RealFrameRate);
            Assert.Equal(1, res.VideoStream.RefFrames);
            Assert.Equal("1/1000", res.VideoStream.TimeBase);
            Assert.Equal(MediaStreamType.Video, res.VideoStream.Type);
            Assert.Equal(1, res.VideoStream.DvVersionMajor);
            Assert.Equal(0, res.VideoStream.DvVersionMinor);
            Assert.Equal(5, res.VideoStream.DvProfile);
            Assert.Equal(6, res.VideoStream.DvLevel);
            Assert.Equal(1, res.VideoStream.RpuPresentFlag);
            Assert.Equal(0, res.VideoStream.ElPresentFlag);
            Assert.Equal(1, res.VideoStream.BlPresentFlag);
            Assert.Equal(0, res.VideoStream.DvBlSignalCompatibilityId);
            Assert.Equal(-180, res.VideoStream.Rotation);

            var audio1 = res.MediaStreams[1];
            Assert.Equal("eac3", audio1.Codec);
            Assert.True(audio1.IsOriginal);
            Assert.Equal(AudioSpatialFormat.DolbyAtmos, audio1.AudioSpatialFormat);

            var audio2 = res.MediaStreams[2];
            Assert.Equal("dts", audio2.Codec);
            Assert.False(audio2.IsOriginal);
            Assert.Equal(AudioSpatialFormat.DTSX, audio2.AudioSpatialFormat);

            Assert.Empty(res.Chapters);
            Assert.Equal("Just color bars", res.Overview);
        }

        [Fact]
        public void GetMediaInfo_Mp4MetaData_Success()
        {
            var bytes = File.ReadAllBytes("Test Data/Probing/video_mp4_metadata.json");
            var internalMediaInfoResult = JsonSerializer.Deserialize<InternalMediaInfoResult>(bytes, _jsonOptions);

            // subtitle handling requires a localization object, set a mock to return the input string
            var mockLocalization = new Mock<ILocalizationManager>();
            mockLocalization.Setup(x => x.GetLocalizedString(It.IsAny<string>())).Returns<string>(x => x);
            ProbeResultNormalizer localizedProbeResultNormalizer = new ProbeResultNormalizer(new NullLogger<EncoderValidatorTests>(), mockLocalization.Object);

            MediaInfo res = localizedProbeResultNormalizer.GetMediaInfo(internalMediaInfoResult, VideoType.VideoFile, false, "Test Data/Probing/video_mp4_metadata.mkv", MediaProtocol.File);

            // [Video, Audio (Main), Audio (Commentary), Subtitle (Main, Spanish), Subtitle (Main, English), Subtitle (Commentary)
            Assert.Equal(6, res.MediaStreams.Count);

            Assert.NotNull(res.VideoStream);
            Assert.Equal(res.MediaStreams[0], res.VideoStream);
            Assert.Equal(0, res.VideoStream.Index);
            Assert.Equal("h264", res.VideoStream.Codec);
            Assert.Equal("High", res.VideoStream.Profile);
            Assert.Equal(MediaStreamType.Video, res.VideoStream.Type);
            Assert.Equal(358, res.VideoStream.Height);
            Assert.Equal(720, res.VideoStream.Width);
            Assert.Equal("2.40:1", res.VideoStream.AspectRatio);
            Assert.True(res.VideoStream.IsAnamorphic); // SAR 32:27 — genuinely anamorphic NTSC DVD 16:9
            Assert.Equal("yuv420p", res.VideoStream.PixelFormat);
            Assert.Equal(31d, res.VideoStream.Level);
            Assert.Equal(1, res.VideoStream.RefFrames);
            Assert.True(res.VideoStream.IsAVC);
            Assert.Equal(120f, res.VideoStream.RealFrameRate);
            Assert.Equal("1/90000", res.VideoStream.TimeBase);
            Assert.Equal(1147365, res.VideoStream.BitRate);
            Assert.Equal(8, res.VideoStream.BitDepth);
            Assert.True(res.VideoStream.IsDefault);
            Assert.Equal("und", res.VideoStream.Language);

            Assert.Equal(MediaStreamType.Audio, res.MediaStreams[1].Type);
            Assert.Equal("aac", res.MediaStreams[1].Codec);
            Assert.Equal(7, res.MediaStreams[1].Channels);
            Assert.True(res.MediaStreams[1].IsDefault);
            Assert.False(res.MediaStreams[1].IsOriginal);
            Assert.Equal("eng", res.MediaStreams[1].Language);
            Assert.Equal("Surround 6.1", res.MediaStreams[1].Title);

            Assert.Equal(MediaStreamType.Audio, res.MediaStreams[2].Type);
            Assert.Equal("aac", res.MediaStreams[2].Codec);
            Assert.Equal(2, res.MediaStreams[2].Channels);
            Assert.False(res.MediaStreams[2].IsDefault);
            Assert.Equal("eng", res.MediaStreams[2].Language);
            Assert.Equal("Commentary", res.MediaStreams[2].Title);

            Assert.Equal("spa", res.MediaStreams[3].Language);
            Assert.Equal(MediaStreamType.Subtitle, res.MediaStreams[3].Type);
            Assert.Equal("DVDSUB", res.MediaStreams[3].Codec);
            Assert.Null(res.MediaStreams[3].Title);
            Assert.False(res.MediaStreams[3].IsHearingImpaired);

            Assert.Equal("eng", res.MediaStreams[4].Language);
            Assert.Equal(MediaStreamType.Subtitle, res.MediaStreams[4].Type);
            Assert.Equal("mov_text", res.MediaStreams[4].Codec);
            Assert.Equal("SDH", res.MediaStreams[4].Title);
            Assert.True(res.MediaStreams[4].IsHearingImpaired);

            Assert.Equal("eng", res.MediaStreams[5].Language);
            Assert.Equal(MediaStreamType.Subtitle, res.MediaStreams[5].Type);
            Assert.Equal("mov_text", res.MediaStreams[5].Codec);
            Assert.Equal("Commentary", res.MediaStreams[5].Title);
            Assert.False(res.MediaStreams[5].IsHearingImpaired);
        }

        [Fact]
        public void GetMediaInfo_TS_Success()
        {
            var bytes = File.ReadAllBytes("Test Data/Probing/video_ts.json");
            var internalMediaInfoResult = JsonSerializer.Deserialize<InternalMediaInfoResult>(bytes, _jsonOptions);

            MediaInfo res = _probeResultNormalizer.GetMediaInfo(internalMediaInfoResult, VideoType.VideoFile, false, "Test Data/Probing/video_metadata.mkv", MediaProtocol.File);

            Assert.Equal(2, res.MediaStreams.Count);

            Assert.False(res.MediaStreams[0].IsAVC);
        }

        [Theory]
        [InlineData("Test Data/Probing/video_ts_no_dimensions.json", null)]
        [InlineData("Test Data/Probing/video_ts_no_dimensions_zero_dar.json", "0:1")]
        public void GetMediaInfo_TSWithoutDimensions_Success(string path, string? expectedAspectRatio)
        {
            var bytes = File.ReadAllBytes(path);
            var internalMediaInfoResult = JsonSerializer.Deserialize<InternalMediaInfoResult>(bytes, _jsonOptions);

            MediaInfo res = _probeResultNormalizer.GetMediaInfo(internalMediaInfoResult, VideoType.VideoFile, false, "http://192.168.1.19:5004/auto/v4", MediaProtocol.Http);

            Assert.Equal(2, res.MediaStreams.Count);

            var video = res.MediaStreams[0];
            Assert.Equal(MediaStreamType.Video, video.Type);
            Assert.Equal("mpeg2video", video.Codec);
            Assert.Null(video.Width);
            Assert.Null(video.Height);
            Assert.Equal(expectedAspectRatio, video.AspectRatio);
            Assert.False(video.IsAnamorphic);
        }

        [Fact]
        public void GetMediaInfo_TSWithUnclassifiedStreams_DoesNotTreatThemAsVideo()
        {
            var bytes = File.ReadAllBytes("Test Data/Probing/video_ts_unclassified_streams.json");
            var internalMediaInfoResult = JsonSerializer.Deserialize<InternalMediaInfoResult>(bytes, _jsonOptions);

            MediaInfo res = _probeResultNormalizer.GetMediaInfo(internalMediaInfoResult, VideoType.VideoFile, false, "http://192.168.1.19:8866/live?channel=1", MediaProtocol.Http);

            Assert.Equal(6, res.MediaStreams.Count);
            Assert.All(res.MediaStreams.Take(4), s => Assert.Equal(MediaStreamType.Data, s.Type));

            var video = Assert.Single(res.MediaStreams, s => s.Type == MediaStreamType.Video);
            Assert.Equal(4, video.Index);
            Assert.Equal("h264", video.Codec);
            Assert.Equal(1280, video.Width);
            Assert.Equal(720, video.Height);

            var audio = Assert.Single(res.MediaStreams, s => s.Type == MediaStreamType.Audio);
            Assert.Equal("ac3", audio.Codec);
        }

        [Fact]
        public void GetMediaInfo_WebM_Success()
        {
            var bytes = File.ReadAllBytes("Test Data/Probing/video_webm.json");
            var internalMediaInfoResult = JsonSerializer.Deserialize<InternalMediaInfoResult>(bytes, _jsonOptions);

            MediaInfo res = _probeResultNormalizer.GetMediaInfo(internalMediaInfoResult, VideoType.VideoFile, false, "Test Data/Probing/video_metadata.webm", MediaProtocol.File);

            Assert.Equal("mkv,webm", res.Container);

            Assert.Equal(2, res.MediaStreams.Count);
            Assert.Equal(540, res.MediaStreams[0].Width);
            Assert.Equal(360, res.MediaStreams[0].Height);
        }

        [Fact]
        public void GetMediaInfo_WebM_Like_Mkv()
        {
            var bytes = File.ReadAllBytes("Test Data/Probing/video_web_like_mkv_with_subtitle.json");
            var internalMediaInfoResult = JsonSerializer.Deserialize<InternalMediaInfoResult>(bytes, _jsonOptions);

            MediaInfo res = _probeResultNormalizer.GetMediaInfo(internalMediaInfoResult, VideoType.VideoFile, false, "Test Data/Probing/video_metadata.mkv", MediaProtocol.File);

            Assert.Equal("mkv", res.Container);
            Assert.Equal(3, res.MediaStreams.Count);
        }

        [Fact]
        public void GetMediaInfo_ContainerCreationTime_KeptOutOfPremiereDate()
        {
            var bytes = File.ReadAllBytes("Test Data/Probing/video_progressive_no_field_order.json");

            var internalMediaInfoResult = JsonSerializer.Deserialize<InternalMediaInfoResult>(bytes, _jsonOptions);
            MediaInfo res = _probeResultNormalizer.GetMediaInfo(internalMediaInfoResult, VideoType.VideoFile, false, "Test Data/Probing/video_progressive_no_field_order.mp4", MediaProtocol.File);

            Assert.Equal(new DateTime(2020, 1, 20, 13, 56, 34, DateTimeKind.Utc), res.ContainerCreationDate);
            Assert.Null(res.PremiereDate);
            Assert.Null(res.ProductionYear);
        }

        [Fact]
        public void GetMediaInfo_ProgressiveVideoNoFieldOrder_Success()
        {
            var bytes = File.ReadAllBytes("Test Data/Probing/video_progressive_no_field_order.json");

            var internalMediaInfoResult = JsonSerializer.Deserialize<InternalMediaInfoResult>(bytes, _jsonOptions);
            MediaInfo res = _probeResultNormalizer.GetMediaInfo(internalMediaInfoResult, VideoType.VideoFile, false, "Test Data/Probing/video_progressive_no_field_order.mp4", MediaProtocol.File);

            Assert.Equal(2, res.MediaStreams.Count);

            Assert.NotNull(res.VideoStream);
            Assert.Equal(res.MediaStreams[0], res.VideoStream);
            Assert.Equal(0, res.VideoStream.Index);
            Assert.Equal("h264", res.VideoStream.Codec);
            Assert.Equal("Main", res.VideoStream.Profile);
            Assert.Equal(MediaStreamType.Video, res.VideoStream.Type);
            Assert.Equal(1080, res.VideoStream.Height);
            Assert.Equal(1920, res.VideoStream.Width);
            Assert.False(res.VideoStream.IsInterlaced);
            Assert.Equal("16:9", res.VideoStream.AspectRatio);
            Assert.Equal("yuv420p", res.VideoStream.PixelFormat);
            Assert.Equal(41d, res.VideoStream.Level);
            Assert.Equal(1, res.VideoStream.RefFrames);
            Assert.True(res.VideoStream.IsAVC);
            Assert.Equal(23.9760246f, res.VideoStream.RealFrameRate);
            Assert.Equal("1/24000", res.VideoStream.TimeBase);
            Assert.Equal(3948341, res.VideoStream.BitRate);
            Assert.Equal(8, res.VideoStream.BitDepth);
            Assert.True(res.VideoStream.IsDefault);
        }

        [Fact]
        public void GetMediaInfo_ProgressiveVideoNoFieldOrder2_Success()
        {
            var bytes = File.ReadAllBytes("Test Data/Probing/video_progressive_no_field_order2.json");

            var internalMediaInfoResult = JsonSerializer.Deserialize<InternalMediaInfoResult>(bytes, _jsonOptions);
            MediaInfo res = _probeResultNormalizer.GetMediaInfo(internalMediaInfoResult, VideoType.VideoFile, false, "Test Data/Probing/video_progressive_no_field_order2.mp4", MediaProtocol.File);

            Assert.Single(res.MediaStreams);

            Assert.NotNull(res.VideoStream);
            Assert.Equal(res.MediaStreams[0], res.VideoStream);
            Assert.Equal(0, res.VideoStream.Index);
            Assert.Equal("h264", res.VideoStream.Codec);
            Assert.Equal("High", res.VideoStream.Profile);
            Assert.Equal(MediaStreamType.Video, res.VideoStream.Type);
            Assert.Equal(720, res.VideoStream.Height);
            Assert.Equal(1280, res.VideoStream.Width);
            Assert.False(res.VideoStream.IsInterlaced);
            Assert.Equal("16:9", res.VideoStream.AspectRatio);
            Assert.Equal("yuv420p", res.VideoStream.PixelFormat);
            Assert.Equal(31d, res.VideoStream.Level);
            Assert.Equal(1, res.VideoStream.RefFrames);
            Assert.True(res.VideoStream.IsAVC);
            Assert.Equal(25f, res.VideoStream.RealFrameRate);
            Assert.Equal("1/12800", res.VideoStream.TimeBase);
            Assert.Equal(53288, res.VideoStream.BitRate);
            Assert.Equal(8, res.VideoStream.BitDepth);
            Assert.True(res.VideoStream.IsDefault);
        }

        [Fact]
        public void GetMediaInfo_InterlacedVideo_Success()
        {
            var bytes = File.ReadAllBytes("Test Data/Probing/video_interlaced.json");

            var internalMediaInfoResult = JsonSerializer.Deserialize<InternalMediaInfoResult>(bytes, _jsonOptions);
            MediaInfo res = _probeResultNormalizer.GetMediaInfo(internalMediaInfoResult, VideoType.VideoFile, false, "Test Data/Probing/video_interlaced.mp4", MediaProtocol.File);

            Assert.Single(res.MediaStreams);

            Assert.NotNull(res.VideoStream);
            Assert.Equal(res.MediaStreams[0], res.VideoStream);
            Assert.Equal(0, res.VideoStream.Index);
            Assert.Equal("h264", res.VideoStream.Codec);
            Assert.Equal("High", res.VideoStream.Profile);
            Assert.Equal(MediaStreamType.Video, res.VideoStream.Type);
            Assert.Equal(720, res.VideoStream.Height);
            Assert.Equal(1280, res.VideoStream.Width);
            Assert.True(res.VideoStream.IsInterlaced);
            Assert.Equal("16:9", res.VideoStream.AspectRatio);
            Assert.Equal("yuv420p", res.VideoStream.PixelFormat);
            Assert.Equal(40d, res.VideoStream.Level);
            Assert.Equal(1, res.VideoStream.RefFrames);
            Assert.True(res.VideoStream.IsAVC);
            Assert.Equal(25f, res.VideoStream.RealFrameRate);
            Assert.Equal("1/12800", res.VideoStream.TimeBase);
            Assert.Equal(56945, res.VideoStream.BitRate);
            Assert.Equal(8, res.VideoStream.BitDepth);
            Assert.True(res.VideoStream.IsDefault);
        }

        [Fact]
        public void GetMediaInfo_MissingVideoBitrate_EstimatedFromContainer()
        {
            // ffprobe did not report a per-stream video bitrate. The video bitrate must be estimated
            // as the container bitrate minus the other (audio) stream bitrates, not reported as the
            // whole container bitrate (see #16248).
            var bytes = File.ReadAllBytes("Test Data/Probing/video_missing_video_bitrate.json");

            var internalMediaInfoResult = JsonSerializer.Deserialize<InternalMediaInfoResult>(bytes, _jsonOptions);
            MediaInfo res = _probeResultNormalizer.GetMediaInfo(internalMediaInfoResult, VideoType.VideoFile, false, "Test Data/Probing/video_missing_video_bitrate.mp4", MediaProtocol.File);

            Assert.Equal(2, res.MediaStreams.Count);

            Assert.NotNull(res.VideoStream);
            Assert.Equal(MediaStreamType.Video, res.VideoStream.Type);

            var audioStream = res.MediaStreams.First(i => i.Type == MediaStreamType.Audio);
            Assert.Equal(128000, audioStream.BitRate);

            // Container bitrate (5128000) minus the audio bitrate (128000).
            Assert.Equal(5000000, res.VideoStream.BitRate);

            // The container bitrate itself must remain the overall container bitrate.
            Assert.Equal(5128000, res.Bitrate);
        }

        [Fact]
        public void GetMediaInfo_NanosecondDurationTag_BitrateComputedFromBytes()
        {
            // The stream carries NUMBER_OF_BYTES and a nanosecond-precision DURATION tag but no
            // bitrate. TimeSpan only supports 7 fractional digits, so the 9-digit DURATION must be
            // trimmed for the duration to parse and the bitrate to be computed (bytes * 8 / seconds).
            var bytes = File.ReadAllBytes("Test Data/Probing/video_nanosecond_duration_bitrate.json");

            var internalMediaInfoResult = JsonSerializer.Deserialize<InternalMediaInfoResult>(bytes, _jsonOptions);
            MediaInfo res = _probeResultNormalizer.GetMediaInfo(internalMediaInfoResult, VideoType.VideoFile, false, "Test Data/Probing/video_nanosecond_duration_bitrate.mkv", MediaProtocol.File);

            Assert.NotNull(res.VideoStream);

            // 10000000 bytes * 8 / 100 seconds.
            Assert.Equal(800000, res.VideoStream.BitRate);
        }

        [Fact]
        public void GetMediaInfo_MissingVideoBitrate_UnknownAudioBitrate_NotEstimated()
        {
            // ffprobe reported no per-stream video bitrate and the audio bitrate cannot be estimated
            // (the audio stream has no channel count, so GetEstimatedAudioBitrate returns null). The
            // video bitrate must be left unset rather than wrongly absorbing the unaccounted audio
            // bitrate (see #16248).
            var bytes = File.ReadAllBytes("Test Data/Probing/video_missing_video_bitrate_unknown_audio.json");

            var internalMediaInfoResult = JsonSerializer.Deserialize<InternalMediaInfoResult>(bytes, _jsonOptions);
            MediaInfo res = _probeResultNormalizer.GetMediaInfo(internalMediaInfoResult, VideoType.VideoFile, false, "Test Data/Probing/video_missing_video_bitrate_unknown_audio.mp4", MediaProtocol.File);

            Assert.Equal(2, res.MediaStreams.Count);

            Assert.NotNull(res.VideoStream);
            Assert.Null(res.VideoStream.BitRate);

            var audioStream = res.MediaStreams.First(i => i.Type == MediaStreamType.Audio);
            Assert.Null(audioStream.BitRate);

            // The overall container bitrate is still reported.
            Assert.Equal(5128000, res.Bitrate);
        }

        [Fact]
        public void GetMediaInfo_VideoWithSingleFrameMjpeg_Success()
        {
            var bytes = File.ReadAllBytes("Test Data/Probing/video_single_frame_mjpeg.json");

            var internalMediaInfoResult = JsonSerializer.Deserialize<InternalMediaInfoResult>(bytes, _jsonOptions);
            MediaInfo res = _probeResultNormalizer.GetMediaInfo(internalMediaInfoResult, VideoType.VideoFile, false, "Test Data/Probing/video_interlaced.mp4", MediaProtocol.File);

            Assert.Equal(3, res.MediaStreams.Count);

            Assert.NotNull(res.VideoStream);
            Assert.Equal(res.MediaStreams[0], res.VideoStream);
            Assert.Equal(0, res.VideoStream.Index);
            Assert.Equal("h264", res.VideoStream.Codec);
            Assert.Equal("High", res.VideoStream.Profile);
            Assert.Equal(MediaStreamType.Video, res.VideoStream.Type);
            Assert.Equal(1080, res.VideoStream.Height);
            Assert.Equal(1920, res.VideoStream.Width);
            Assert.False(res.VideoStream.IsInterlaced);
            Assert.Equal("16:9", res.VideoStream.AspectRatio);
            Assert.Equal("yuv420p", res.VideoStream.PixelFormat);
            Assert.Equal(42d, res.VideoStream.Level);
            Assert.Equal(1, res.VideoStream.RefFrames);
            Assert.True(res.VideoStream.IsAVC);
            Assert.Equal(50f, res.VideoStream.RealFrameRate);
            Assert.Equal("1/1000", res.VideoStream.TimeBase);
            Assert.Equal(8, res.VideoStream.BitDepth);
            Assert.True(res.VideoStream.IsDefault);

            var mjpeg = res.MediaStreams[2];
            Assert.NotNull(mjpeg);
            Assert.Equal("mjpeg", mjpeg.Codec);
        }

        [Fact]
        public void GetMediaInfo_MusicVideo_Success()
        {
            var bytes = File.ReadAllBytes("Test Data/Probing/music_video_metadata.json");
            var internalMediaInfoResult = JsonSerializer.Deserialize<InternalMediaInfoResult>(bytes, _jsonOptions);
            MediaInfo res = _probeResultNormalizer.GetMediaInfo(internalMediaInfoResult, VideoType.VideoFile, false, "Test Data/Probing/music_video.mkv", MediaProtocol.File);

            Assert.Equal("The Title", res.Name);
            Assert.Equal("Title, The", res.ForcedSortName);
            Assert.Single(res.Artists);
            Assert.Equal("The Artist", res.Artists[0]);
            Assert.Equal("Album", res.Album);
            Assert.Equal(2021, res.ProductionYear);
            Assert.True(res.PremiereDate.HasValue);
            Assert.Equal(DateTime.Parse("2021-01-01T00:00Z", DateTimeFormatInfo.CurrentInfo, DateTimeStyles.AdjustToUniversal), res.PremiereDate);
        }

        [Fact]
        public void GetMediaInfo_GivenOriginalDateContainsOnlyYear_Success()
        {
            var bytes = File.ReadAllBytes("Test Data/Probing/music_year_only_metadata.json");
            var internalMediaInfoResult = JsonSerializer.Deserialize<InternalMediaInfoResult>(bytes, _jsonOptions);
            MediaInfo res = _probeResultNormalizer.GetMediaInfo(internalMediaInfoResult, null, true, "Test Data/Probing/music.flac", MediaProtocol.File);

            Assert.Equal("Baker Street", res.Name);
            Assert.Single(res.Artists);
            Assert.Equal("Gerry Rafferty", res.Artists[0]);
            Assert.Equal("City to City", res.Album);
            Assert.Equal(1978, res.ProductionYear);
            Assert.True(res.PremiereDate.HasValue);
            Assert.Equal(DateTime.Parse("1978-01-01T00:00Z", DateTimeFormatInfo.CurrentInfo, DateTimeStyles.AdjustToUniversal), res.PremiereDate);
            Assert.Contains("Electronic", res.Genres);
            Assert.Contains("Ambient", res.Genres);
            Assert.Contains("Pop", res.Genres);
            Assert.Contains("Jazz", res.Genres);
        }

        [Fact]
        public void GetMediaInfo_Music_Success()
        {
            var bytes = File.ReadAllBytes("Test Data/Probing/music_metadata.json");
            var internalMediaInfoResult = JsonSerializer.Deserialize<InternalMediaInfoResult>(bytes, _jsonOptions);
            MediaInfo res = _probeResultNormalizer.GetMediaInfo(internalMediaInfoResult, null, true, "Test Data/Probing/music.flac", MediaProtocol.File);

            Assert.Equal("UP NO MORE", res.Name);
            Assert.Single(res.Artists);
            Assert.Equal("TWICE", res.Artists[0]);
            Assert.Equal("Eyes wide open", res.Album);
            Assert.Equal(2020, res.ProductionYear);
            Assert.True(res.PremiereDate.HasValue);
            Assert.Equal(DateTime.Parse("2020-10-26T00:00Z", DateTimeFormatInfo.CurrentInfo, DateTimeStyles.AdjustToUniversal), res.PremiereDate);
            Assert.Equal(22, res.People.Length);
            Assert.Equal("Krysta Youngs", res.People[0].Name);
            Assert.Equal(PersonKind.Composer, res.People[0].Type);
            Assert.Equal("Julia Ross", res.People[1].Name);
            Assert.Equal(PersonKind.Composer, res.People[1].Type);
            Assert.Equal("Yiwoomin", res.People[2].Name);
            Assert.Equal(PersonKind.Composer, res.People[2].Type);
            Assert.Equal("Ji-hyo Park", res.People[3].Name);
            Assert.Equal(PersonKind.Lyricist, res.People[3].Type);
            Assert.Equal("Yiwoomin", res.People[4].Name);
            Assert.Equal(PersonKind.Actor, res.People[4].Type);
            Assert.Equal("Electric Piano", res.People[4].Role);
            Assert.Equal(4, res.Genres.Length);
            Assert.Contains("Electronic", res.Genres);
            Assert.Contains("Trance", res.Genres);
            Assert.Contains("Dance", res.Genres);
            Assert.Contains("Jazz", res.Genres);
        }

        [Theory]
        [InlineData("Forced", "eng", true, false, false)]
        [InlineData("DEFAULT", "eng", false, true, false)]
        [InlineData("sdh", "eng", false, false, true)]
        [InlineData("HI", "eng", false, false, true)]
        [InlineData("hi", "hi", false, false, false)] // Hindi language code - should not mark HI from 'hi' in title
        [InlineData("hi", "hin", false, false, false)] // Hindi three-letter code - should not mark HI from 'hi' in title
        [InlineData("somethinghithere", "eng", false, false, false)] // 'hi' in the middle of a word must NOT match
        [InlineData("Hindi", "eng", false, false, false)] // 'hi' contained within a larger word must NOT match
        [InlineData("fOrCeD dEfAuLt sDh", "eng", true, true, true)] // mixed case, all flags
        [InlineData("Forced Default SDH", "eng", true, true, true)] // all flags, normal case
        public void AnalyzeSubtitleTitle_Flags_FromTitle_Combinations(string title, string language, bool expForced, bool expDefault, bool expHi)
        {
            var internalMediaInfoResult = new InternalMediaInfoResult
            {
                Streams = new[]
                {
                    new MediaStreamInfo
                    {
                        Index = 0,
                        CodecType = CodecType.Subtitle,
                        CodecName = "subrip",
                        Tags = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                        {
                            { "title", title },
                            { "language", language }
                        },
                        Disposition = new System.Collections.Generic.Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                        {
                            { "default", 0 },
                            { "forced", 0 },
                            { "hearing_impaired", 0 }
                        }
                    }
                }
            };

            var mockLocalization = new Mock<ILocalizationManager>();
            mockLocalization.Setup(x => x.GetLocalizedString(It.IsAny<string>())).Returns<string>(x => x);
            var localizedProbeResultNormalizer = new ProbeResultNormalizer(new NullLogger<EncoderValidatorTests>(), mockLocalization.Object);

            var res = localizedProbeResultNormalizer.GetMediaInfo(internalMediaInfoResult, VideoType.VideoFile, false, "Test Data/Probing/generated/synthetic.mkv", MediaProtocol.File);

            Assert.Single(res.MediaStreams);
            var sub = res.MediaStreams[0];
            Assert.Equal(MediaStreamType.Subtitle, sub.Type);
            Assert.Equal(language, sub.Language);
            Assert.Equal(expForced, sub.IsForced);
            Assert.Equal(expDefault, sub.IsDefault);
            Assert.Equal(expHi, sub.IsHearingImpaired);

            // Case A: default disposition set, others absent
            var withDefaultDisp = new InternalMediaInfoResult
            {
                Streams = new[]
                {
                    new MediaStreamInfo
                    {
                        Index = 0,
                        CodecType = CodecType.Subtitle,
                        CodecName = "subrip",
                        Tags = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                        {
                            { "title", title },
                            { "language", language }
                        },
                        Disposition = new System.Collections.Generic.Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                        {
                            { "default", 1 },
                            { "forced", 0 },
                            { "hearing_impaired", 0 }
                        }
                    }
                }
            };
            var resDefault = localizedProbeResultNormalizer.GetMediaInfo(withDefaultDisp, VideoType.VideoFile, false, "Test Data/Probing/generated/synthetic.mkv", MediaProtocol.File);
            Assert.Single(resDefault.MediaStreams);
            var subDefault = resDefault.MediaStreams[0];
            Assert.True(subDefault.IsDefault); // disposition wins or stays true
            Assert.Equal(expForced, subDefault.IsForced); // forced inferred from title if present
            Assert.Equal(expHi, subDefault.IsHearingImpaired); // HI inferred from title if present

            // Case B: forced disposition set, others absent
            var withForcedDisp = new InternalMediaInfoResult
            {
                Streams = new[]
                {
                    new MediaStreamInfo
                    {
                        Index = 0,
                        CodecType = CodecType.Subtitle,
                        CodecName = "subrip",
                        Tags = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                        {
                            { "title", title },
                            { "language", language }
                        },
                        Disposition = new System.Collections.Generic.Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                        {
                            { "default", 0 },
                            { "forced", 1 },
                            { "hearing_impaired", 0 }
                        }
                    }
                }
            };
            var resForced = localizedProbeResultNormalizer.GetMediaInfo(withForcedDisp, VideoType.VideoFile, false, "Test Data/Probing/generated/synthetic.mkv", MediaProtocol.File);
            Assert.Single(resForced.MediaStreams);
            var subForced = resForced.MediaStreams[0];
            Assert.True(subForced.IsForced); // disposition wins or stays true
            Assert.Equal(expDefault, subForced.IsDefault); // default inferred from title if present
            Assert.Equal(expHi, subForced.IsHearingImpaired); // HI inferred from title if present

            // Case C: hearing impaired disposition set, others absent
            var withHiDisp = new InternalMediaInfoResult
            {
                Streams = new[]
                {
                    new MediaStreamInfo
                    {
                        Index = 0,
                        CodecType = CodecType.Subtitle,
                        CodecName = "subrip",
                        Tags = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                        {
                            { "title", title },
                            { "language", language }
                        },
                        Disposition = new System.Collections.Generic.Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                        {
                            { "default", 0 },
                            { "forced", 0 },
                            { "hearing_impaired", 1 }
                        }
                    }
                }
            };
            var resHi = localizedProbeResultNormalizer.GetMediaInfo(withHiDisp, VideoType.VideoFile, false, "Test Data/Probing/generated/synthetic.mkv", MediaProtocol.File);
            Assert.Single(resHi.MediaStreams);
            var subHi = resHi.MediaStreams[0];
            Assert.True(subHi.IsHearingImpaired); // disposition wins or stays true
            Assert.Equal(expForced, subHi.IsForced); // forced inferred from title if present
            Assert.Equal(expDefault, subHi.IsDefault); // default inferred from title if present
        }
    }
}
