using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.IO;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Streaming;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Moq;
using Xunit;

using IConfiguration = Microsoft.Extensions.Configuration.IConfiguration;

namespace Jellyfin.Controller.Tests.MediaEncoding;

public class EncodingHelperTests
{
    [Theory]
    [InlineData(40, true)]
    [InlineData(41, true)]
    [InlineData(256, true)]
    [InlineData(257, false)]
    public void ContainerValidationRegex_EnforcesLengthLimit(int length, bool valid)
    {
        var value = new string('a', length);
        var validator = new RegularExpressionAttribute(EncodingHelper.ContainerValidationRegexStr);
        Assert.Equal(valid, validator.IsValid(value));
        Assert.Equal(valid, EncodingHelper.ContainerValidationRegex().IsMatch(value));
    }

    [Fact]
    public void GetMapArgs_NoSubtitle_ExcludesAllSubs()
    {
        var state = BuildState(subtitle: null, deliveryMethod: null);
        var args = CreateHelper().GetMapArgs(state);

        Assert.Contains("-map -0:s", args, StringComparison.Ordinal);
        Assert.DoesNotContain("-map 1:", args, StringComparison.Ordinal);
    }

    [Fact]
    public void GetMapArgs_InternalSrt_MapsFromPrimaryInput()
    {
        var sub = new MediaStream { Index = 2, Type = MediaStreamType.Subtitle, Codec = "srt" };
        var state = BuildState(sub, SubtitleDeliveryMethod.Embed);
        var args = CreateHelper().GetMapArgs(state);

        Assert.Contains("-map 0:2", args, StringComparison.Ordinal);
        Assert.DoesNotContain("-map 1:", args, StringComparison.Ordinal);
    }

    [Fact]
    public void GetMapArgs_InternalSubAtHigherIndex_MapsCorrectIndex()
    {
        var sub0 = new MediaStream { Index = 2, Type = MediaStreamType.Subtitle, Codec = "srt" };
        var sub1 = new MediaStream { Index = 3, Type = MediaStreamType.Subtitle, Codec = "ass" };
        var state = BuildState(sub1, SubtitleDeliveryMethod.Embed, additionalStreams: [sub0, sub1]);
        var args = CreateHelper().GetMapArgs(state);

        Assert.Contains("-map 0:3", args, StringComparison.Ordinal);
    }

    [Fact]
    public void GetMapArgs_ExternalSrt_MapsFirstStreamFromInput1()
    {
        var sub = new MediaStream
        {
            Index = 2,
            Type = MediaStreamType.Subtitle,
            Codec = "srt",
            IsExternal = true,
            SupportsExternalStream = true,
            Path = "/media/movie.en.srt"
        };
        var state = BuildState(sub, SubtitleDeliveryMethod.Embed);
        var args = CreateHelper().GetMapArgs(state);

        Assert.Contains("-map 1:0", args, StringComparison.Ordinal);
    }

    [Fact]
    public void GetMapArgs_SecondExternalSrt_StillMaps1Colon0()
    {
        // Two separate .srt files — selecting the second one still maps 1:0
        // because Jellyfin feeds only the selected file as ffmpeg input 1.
        var ext1 = new MediaStream
        {
            Index = 2,
            Type = MediaStreamType.Subtitle,
            Codec = "srt",
            IsExternal = true,
            SupportsExternalStream = true,
            Path = "/media/movie.en.srt"
        };
        var ext2 = new MediaStream
        {
            Index = 3,
            Type = MediaStreamType.Subtitle,
            Codec = "srt",
            IsExternal = true,
            SupportsExternalStream = true,
            Path = "/media/movie.fr.srt"
        };
        var state = BuildState(ext2, SubtitleDeliveryMethod.Embed, additionalStreams: [ext1, ext2]);
        var args = CreateHelper().GetMapArgs(state);

        Assert.Contains("-map 1:0", args, StringComparison.Ordinal);
    }

    [Fact]
    public void GetMapArgs_MksFirstTrack_MapsInFileIndex0()
    {
        var mks0 = new MediaStream
        {
            Index = 2,
            Type = MediaStreamType.Subtitle,
            Codec = "subrip",
            IsExternal = true,
            SupportsExternalStream = true,
            Path = "/media/movie.mks"
        };
        var mks1 = new MediaStream
        {
            Index = 3,
            Type = MediaStreamType.Subtitle,
            Codec = "ass",
            IsExternal = true,
            SupportsExternalStream = true,
            Path = "/media/movie.mks"
        };
        var state = BuildState(mks0, SubtitleDeliveryMethod.Embed, additionalStreams: [mks0, mks1]);
        var args = CreateHelper().GetMapArgs(state);

        Assert.Contains("-map 1:0", args, StringComparison.Ordinal);
    }

    [Fact]
    public void GetMapArgs_MksSecondTrack_MapsInFileIndex1()
    {
        var mks0 = new MediaStream
        {
            Index = 2,
            Type = MediaStreamType.Subtitle,
            Codec = "subrip",
            IsExternal = true,
            SupportsExternalStream = true,
            Path = "/media/movie.mks"
        };
        var mks1 = new MediaStream
        {
            Index = 3,
            Type = MediaStreamType.Subtitle,
            Codec = "ass",
            IsExternal = true,
            SupportsExternalStream = true,
            Path = "/media/movie.mks"
        };
        var mks2 = new MediaStream
        {
            Index = 4,
            Type = MediaStreamType.Subtitle,
            Codec = "subrip",
            IsExternal = true,
            SupportsExternalStream = true,
            Path = "/media/movie.mks"
        };
        var state = BuildState(mks1, SubtitleDeliveryMethod.Embed, additionalStreams: [mks0, mks1, mks2]);
        var args = CreateHelper().GetMapArgs(state);

        Assert.Contains("-map 1:1", args, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(SubtitleDeliveryMethod.Embed, true, "movie.idx")]
    [InlineData(SubtitleDeliveryMethod.Encode, true, "movie.idx")]
    [InlineData(SubtitleDeliveryMethod.Embed, false, "movie.sub")]
    [InlineData(SubtitleDeliveryMethod.Encode, false, "movie.sub")]
    public void GetInputArgument_VobSub_UsesCorrectPath(
        SubtitleDeliveryMethod deliveryMethod,
        bool createIdxFile,
        string expectedFilename)
    {
        var tempDir = Directory.CreateTempSubdirectory("jellyfin-test-");
        try
        {
            var subFile = Path.Combine(tempDir.FullName, "movie.sub");
            File.WriteAllText(subFile, "dummy");

            if (createIdxFile)
            {
                File.WriteAllText(Path.Combine(tempDir.FullName, "movie.idx"), "dummy");
            }

            var sub = new MediaStream
            {
                Index = 2,
                Type = MediaStreamType.Subtitle,
                Codec = "dvdsub",
                IsExternal = true,
                SupportsExternalStream = true,
                Path = subFile
            };
            var state = BuildState(sub, deliveryMethod);
            var inputArgs = CreateHelper().GetInputArgument(state, new EncodingOptions(), null);

            Assert.Contains(expectedFilename, inputArgs, StringComparison.Ordinal);
        }
        finally
        {
            tempDir.Delete(true);
        }
    }

    [Theory]
    [InlineData("pgssub", "/media/movie.en.sup", TranscodingJobType.Hls, SubtitleDeliveryMethod.Encode, false)]
    [InlineData("dvdsub", "/media/movie.en.idx", TranscodingJobType.Hls, SubtitleDeliveryMethod.Encode, false)]
    [InlineData("pgssub", "/media/movie.mks", TranscodingJobType.Progressive, SubtitleDeliveryMethod.Encode, false)]
    [InlineData("pgssub", "/media/movie.en.sup", TranscodingJobType.Hls, SubtitleDeliveryMethod.External, true)]
    public void GetInputArgument_ExternalGraphicalSubtitleWithSeek_EmitsSeekTimestampAndNoAccurateSeek(
        string codec,
        string subtitlePath,
        TranscodingJobType jobType,
        SubtitleDeliveryMethod deliveryMethod,
        bool alwaysBurnIn)
    {
        var sub = new MediaStream
        {
            Index = 2,
            Type = MediaStreamType.Subtitle,
            Codec = codec,
            IsExternal = true,
            SupportsExternalStream = true,
            Path = subtitlePath
        };
        var state = BuildState(sub, deliveryMethod, jobType);
        state.OutputVideoCodec = "libx264";
        state.RunTimeTicks = TimeSpan.FromHours(1).Ticks;
        state.BaseRequest.StartTimeTicks = TimeSpan.FromMilliseconds(489_489).Ticks;
        state.BaseRequest.AlwaysBurnInSubtitleWhenTranscoding = alwaysBurnIn;

        var inputArgs = CreateHelper().GetInputArgument(state, new EncodingOptions(), "mp4");

        var expectedSubInput = "-seek_timestamp 1 -ss 00:08:09.489 -noaccurate_seek -i file:\"" + subtitlePath + "\"";
        Assert.Contains(expectedSubInput, inputArgs, StringComparison.Ordinal);
        Assert.DoesNotContain("-seek_timestamp 1  -ss", inputArgs, StringComparison.Ordinal);
        Assert.True(
            inputArgs.IndexOf("-seek_timestamp 1", StringComparison.Ordinal)
            > inputArgs.IndexOf("-i file:\"/media/movie.mkv\"", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0L)]
    public void GetInputArgument_ExternalGraphicalSubtitleWithoutSeek_OmitsSeekTimestampAndNoAccurateSeek(long? startTimeTicks)
    {
        var sub = new MediaStream
        {
            Index = 2,
            Type = MediaStreamType.Subtitle,
            Codec = "pgssub",
            IsExternal = true,
            SupportsExternalStream = true,
            Path = "/media/movie.en.sup"
        };
        var state = BuildState(sub, SubtitleDeliveryMethod.Encode, TranscodingJobType.Hls);
        state.OutputVideoCodec = "libx264";
        state.RunTimeTicks = TimeSpan.FromHours(1).Ticks;
        state.BaseRequest.StartTimeTicks = startTimeTicks;

        var inputArgs = CreateHelper().GetInputArgument(state, new EncodingOptions(), "mp4");

        Assert.DoesNotContain("-seek_timestamp", inputArgs, StringComparison.Ordinal);
        Assert.DoesNotContain("-ss", inputArgs, StringComparison.Ordinal);
        Assert.DoesNotContain("-noaccurate_seek", inputArgs, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("srt", "/media/movie.en.srt")]
    [InlineData("ass", "/media/movie.en.ass")]
    [InlineData("pgssub", "/media/movie.en.sup")]
    public void GetInputArgument_ExternalSubtitleEmbedWithSeek_EmitsSeekTimestampWithoutNoAccurateSeek(
        string codec,
        string subtitlePath)
    {
        var sub = new MediaStream
        {
            Index = 2,
            Type = MediaStreamType.Subtitle,
            Codec = codec,
            IsExternal = true,
            SupportsExternalStream = true,
            Path = subtitlePath
        };
        var state = BuildState(sub, SubtitleDeliveryMethod.Embed);
        state.OutputVideoCodec = "libx264";
        state.RunTimeTicks = TimeSpan.FromHours(1).Ticks;
        state.BaseRequest.StartTimeTicks = TimeSpan.FromMilliseconds(489_489).Ticks;

        var inputArgs = CreateHelper().GetInputArgument(state, new EncodingOptions(), null);

        Assert.Contains(
            "-seek_timestamp 1 -ss 00:08:09.489 -i file:\"" + subtitlePath + "\"",
            inputArgs,
            StringComparison.Ordinal);
        Assert.DoesNotContain("-noaccurate_seek", inputArgs, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(SubtitleDeliveryMethod.Embed)]
    [InlineData(SubtitleDeliveryMethod.Encode)]
    public void GetInputArgument_ExternalSubtitleWhenFastSeekIncludesNoAccurateSeek_DoesNotDuplicateFlag(
        SubtitleDeliveryMethod deliveryMethod)
    {
        var sub = new MediaStream
        {
            Index = 2,
            Type = MediaStreamType.Subtitle,
            Codec = "pgssub",
            IsExternal = true,
            SupportsExternalStream = true,
            Path = "/media/movie.en.sup"
        };
        var state = BuildState(sub, deliveryMethod, TranscodingJobType.Hls);
        state.InputContainer = "mkv";
        state.OutputVideoCodec = "copy";
        state.OutputAudioCodec = "aac";
        state.RunTimeTicks = TimeSpan.FromHours(1).Ticks;
        state.BaseRequest.StartTimeTicks = TimeSpan.FromMilliseconds(489_489).Ticks;

        var inputArgs = CreateHelper().GetInputArgument(state, new EncodingOptions(), "mp4");

        Assert.Contains(
            "-seek_timestamp 1 -ss 00:08:09.989 -noaccurate_seek -i file:\"/media/movie.en.sup\"",
            inputArgs,
            StringComparison.Ordinal);
        Assert.Equal(
            inputArgs.IndexOf("-noaccurate_seek", StringComparison.Ordinal),
            inputArgs.LastIndexOf("-noaccurate_seek", StringComparison.Ordinal));
    }

    [Fact]
    public void GetInputArgument_ExternalSubtitleAndExternalAudioWithSeek_OnlyAppliesSeekTimestampToSubtitle()
    {
        var sub = new MediaStream
        {
            Index = 2,
            Type = MediaStreamType.Subtitle,
            Codec = "pgssub",
            IsExternal = true,
            SupportsExternalStream = true,
            Path = "/media/movie.en.sup"
        };
        var state = BuildState(sub, SubtitleDeliveryMethod.Encode, TranscodingJobType.Hls);
        state.AudioStream.IsExternal = true;
        state.AudioStream.Path = "/media/movie.en.mka";
        state.OutputVideoCodec = "libx264";
        state.RunTimeTicks = TimeSpan.FromHours(1).Ticks;
        state.BaseRequest.StartTimeTicks = TimeSpan.FromSeconds(120).Ticks;

        var helper = CreateHelper();
        var inputModifier = helper.GetInputModifier(state, new EncodingOptions(), "mp4");
        var inputArgs = helper.GetInputArgument(state, new EncodingOptions(), "mp4");

        Assert.DoesNotContain("-seek_timestamp", inputModifier, StringComparison.Ordinal);
        Assert.Contains(
            "-seek_timestamp 1 -ss 00:02:00.000 -noaccurate_seek -i file:\"/media/movie.en.sup\"",
            inputArgs,
            StringComparison.Ordinal);
        Assert.Contains(
            " -ss 00:02:00.000 -i \"/media/movie.en.mka\"",
            inputArgs,
            StringComparison.Ordinal);
        Assert.Equal(
            inputArgs.IndexOf("-seek_timestamp", StringComparison.Ordinal),
            inputArgs.LastIndexOf("-seek_timestamp", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("aac", 44100, 44100)] // non-opus: requested rate must be preserved (issue #17026)
    [InlineData("aac", 48000, 48000)]
    [InlineData("mp3", 22050, 22050)]
    [InlineData("flac", 96000, 96000)]
    [InlineData("opus", 44100, 48000)] // opus: must snap to a libopus-supported rate
    [InlineData("opus", 22050, 24000)]
    [InlineData("opus", 8000, 8000)]
    public void GetProgressiveAudioFullCommandLine_SampleRate_OnlyClampedForOpus(
        string audioCodec,
        int requestedSampleRate,
        int expectedSampleRate)
    {
        var state = BuildAudioState(audioCodec, requestedSampleRate);
        var args = CreateHelper().GetProgressiveAudioFullCommandLine(state, new EncodingOptions(), "/tmp/out");

        Assert.Contains("-ar " + expectedSampleRate, args, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("wav")]
    [InlineData("flac")]
    [InlineData("mp3")]
    public void GetProgressiveAudioFullCommandLine_PcmInRealContainer_KeepsContainerMuxer(string outputContainer)
    {
        // A pcm_* encoder must not drag the raw muxer into a container that writes its own header,
        // or the client gets headerless PCM behind the container's content type.
        var state = BuildAudioState("pcm_s16le", 48000, outputContainer);
        var args = CreateHelper().GetProgressiveAudioFullCommandLine(state, new EncodingOptions(), "/tmp/out");

        Assert.DoesNotContain("-f s16le", args, StringComparison.Ordinal);
    }

    [Fact]
    public void GetProgressiveAudioFullCommandLine_PcmInPcmContainer_ForcesRawMuxer()
    {
        // The raw-PCM route added in #10321 for I2S/MCU clients must keep working.
        var state = BuildAudioState("pcm_s16le", 48000, "pcm");
        var args = CreateHelper().GetProgressiveAudioFullCommandLine(state, new EncodingOptions(), "/tmp/out");

        Assert.Contains("-f s16le", args, StringComparison.Ordinal);
    }

    [Fact]
    public void GetProgressiveAudioFullCommandLine_PcmWithoutBitrate_EmitsNoEmptySampleRate()
    {
        // AudioBitRate is optional; it used to be emitted as `-ar <null>`, producing a bare `-ar`
        // that made ffmpeg abort with "Expected number for ar" and the request fail with HTTP 500.
        var state = BuildAudioState("pcm_s16le", 48000, "wav");
        state.BaseRequest.AudioBitRate = null;
        var args = CreateHelper().GetProgressiveAudioFullCommandLine(state, new EncodingOptions(), "/tmp/out");

        Assert.DoesNotContain("-ar -", args, StringComparison.Ordinal);
        Assert.DoesNotContain("-ar  ", args, StringComparison.Ordinal);
        Assert.Contains("-ar 48000", args, StringComparison.Ordinal);
    }

    [Fact]
    public void GetProgressiveAudioFullCommandLine_StereoDownmix_AppliesDownMixAlgorithm()
    {
        // Issue #18194: -ac 2 alone drops the LFE channel, the configured downmix filter must be applied.
        var state = BuildAudioState("aac", 48000);
        state.AudioStream.Channels = 6;
        state.AudioStream.ChannelLayout = "5.1";
        state.OutputAudioChannels = 2;
        var options = new EncodingOptions { DownMixStereoAlgorithm = DownMixStereoAlgorithms.Dave750, DownMixAudioBoost = 1 };
        var args = CreateHelper().GetProgressiveAudioFullCommandLine(state, options, "/tmp/out");

        Assert.Contains(
            "-af \"" + DownMixAlgorithmsHelper.AlgorithmFilterStrings[(DownMixStereoAlgorithms.Dave750, "5.1")] + "\"",
            args,
            StringComparison.Ordinal);
    }

    [Fact]
    public void GetProgressiveAudioFullCommandLine_NoDownmix_EmitsNoAudioFilter()
    {
        var state = BuildAudioState("aac", 48000);
        state.AudioStream.Channels = 2;
        state.OutputAudioChannels = 2;
        var options = new EncodingOptions { DownMixStereoAlgorithm = DownMixStereoAlgorithms.Dave750 };
        var args = CreateHelper().GetProgressiveAudioFullCommandLine(state, options, "/tmp/out");

        Assert.DoesNotContain("-af", args, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    public void GetProgressiveVideoAudioArguments_NonStereoOutput_KeepsChannelCount(int outputChannels)
    {
        // The downmix filter only applies to stereo output, so -ac must not be dropped otherwise.
        var state = BuildAudioState("aac", 48000);
        state.AudioStream.Channels = 6;
        state.AudioStream.ChannelLayout = "5.1";
        state.OutputAudioChannels = outputChannels;
        var options = new EncodingOptions { DownMixStereoAlgorithm = DownMixStereoAlgorithms.Dave750 };
        var args = CreateHelper().GetProgressiveVideoAudioArguments(state, options);

        Assert.Contains("-ac " + outputChannels, args, StringComparison.Ordinal);
        Assert.DoesNotContain("pan=", args, StringComparison.Ordinal);
    }

    [Fact]
    public void GetProgressiveVideoAudioArguments_StereoDownmix_UsesFilterInsteadOfChannelCount()
    {
        var state = BuildAudioState("aac", 48000);
        state.AudioStream.Channels = 6;
        state.AudioStream.ChannelLayout = "5.1";
        state.OutputAudioChannels = 2;
        var options = new EncodingOptions { DownMixStereoAlgorithm = DownMixStereoAlgorithms.Dave750 };
        var args = CreateHelper().GetProgressiveVideoAudioArguments(state, options);

        Assert.DoesNotContain("-ac ", args, StringComparison.Ordinal);
        Assert.Contains("pan=stereo", args, StringComparison.Ordinal);
    }

    private static EncodingJobInfo BuildAudioState(string audioCodec, int requestedSampleRate, string? outputContainer = null)
    {
        var audio = new MediaStream { Index = 0, Type = MediaStreamType.Audio, Codec = "flac", SampleRate = 96000 };

        return new EncodingJobInfo(TranscodingJobType.Progressive)
        {
            OutputContainer = outputContainer,
            MediaSource = new MediaSourceInfo
            {
                Container = "flac",
                MediaStreams = new List<MediaStream> { audio },
                Path = "/media/track.flac",
                Protocol = MediaProtocol.File,
            },
            AudioStream = audio,
            OutputAudioCodec = audioCodec,
            BaseRequest = new VideoRequestDto
            {
                AudioCodec = audioCodec,
                AudioSampleRate = requestedSampleRate,
            },
            IsVideoRequest = false,
            IsInputVideo = false,
        };
    }

    private static EncodingJobInfo BuildState(
        MediaStream? subtitle,
        SubtitleDeliveryMethod? deliveryMethod,
        TranscodingJobType transcodingType = TranscodingJobType.Progressive,
        MediaStream[]? additionalStreams = null)
    {
        var video = new MediaStream { Index = 0, Type = MediaStreamType.Video, Codec = "h264" };
        var audio = new MediaStream { Index = 1, Type = MediaStreamType.Audio, Codec = "aac" };
        var streams = new List<MediaStream> { video, audio };

        if (additionalStreams is not null)
        {
            streams.AddRange(additionalStreams);
        }
        else if (subtitle is not null)
        {
            streams.Add(subtitle);
        }

        return new EncodingJobInfo(transcodingType)
        {
            MediaSource = new MediaSourceInfo
            {
                Container = "mkv",
                MediaStreams = streams,
            },
            VideoStream = video,
            AudioStream = audio,
            SubtitleStream = subtitle,
            SubtitleDeliveryMethod = deliveryMethod ?? SubtitleDeliveryMethod.Drop,
            BaseRequest = new VideoRequestDto(),
            IsVideoRequest = true,
            IsInputVideo = true,
        };
    }

    private static EncodingHelper CreateHelper()
    {
        var appPaths = Mock.Of<IApplicationPaths>();
        var mediaEncoder = new Mock<IMediaEncoder>();
        mediaEncoder.Setup(e => e.GetTimeParameter(It.IsAny<long>()))
            .Returns((long ticks) => TimeSpan.FromTicks(ticks).ToString(@"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture));
        mediaEncoder.Setup(e => e.GetInputPathArgument(It.IsAny<EncodingJobInfo>()))
            .Returns("file:\"/media/movie.mkv\"");
        mediaEncoder.SetupGet(e => e.EncoderVersion).Returns(new Version(8, 1, 3));
        var subtitleEncoder = new Mock<ISubtitleEncoder>();
        var config = new Mock<IConfiguration>();
        var configurationManager = new Mock<IConfigurationManager>();
        var pathManager = new Mock<IPathManager>();

        return new EncodingHelper(
            appPaths,
            mediaEncoder.Object,
            subtitleEncoder.Object,
            config.Object,
            configurationManager.Object,
            pathManager.Object);
    }
}
