using System;
using System.Globalization;
using Jellyfin.LiveTv.IO;
using Xunit;

namespace Jellyfin.LiveTv.Tests.IO;

public class HlsVariantSelectorTests
{
    // ffprobe before FFmpeg 8.1 reports no stream ids for HLS.
    private const string ProbeWithoutIds = "{\"programs\":["
        + "{\"program_id\":0,\"streams\":[{\"index\":0,\"codec_type\":\"video\",\"width\":640,\"height\":360},{\"index\":1,\"codec_type\":\"audio\",\"channels\":2}]},"
        + "{\"program_id\":1,\"streams\":[{\"index\":2,\"codec_type\":\"video\",\"width\":1920,\"height\":1080},{\"index\":3,\"codec_type\":\"audio\",\"channels\":2},{\"index\":4,\"codec_type\":\"audio\",\"channels\":6}]}]}";

    // source is the index of the playlist the stream came from, which ffprobe reports as its id.
    private static string Video(int index, int source, int width, int height, bool attachedPic = false)
        => string.Format(
            CultureInfo.InvariantCulture,
            "{{\"index\":{0},\"id\":\"0x{1:x}\",\"codec_type\":\"video\",\"width\":{2},\"height\":{3},\"disposition\":{{\"default\":0,\"attached_pic\":{4}}}}}",
            index,
            source,
            width,
            height,
            attachedPic ? 1 : 0);

    private static string Audio(int index, int source, int channels = 2, bool isDefault = false)
        => string.Format(
            CultureInfo.InvariantCulture,
            "{{\"index\":{0},\"id\":\"0x{1:x}\",\"codec_type\":\"audio\",\"channels\":{2},\"disposition\":{{\"default\":{3},\"attached_pic\":0}}}}",
            index,
            source,
            channels,
            isDefault ? 1 : 0);

    private static string Subtitle(int index, int source)
        => string.Format(CultureInfo.InvariantCulture, "{{\"index\":{0},\"id\":\"0x{1:x}\",\"codec_type\":\"subtitle\",\"disposition\":{{\"default\":1}}}}", index, source);

    private static string Program(int id, long? bitrate, params string[] streams)
        => string.Format(
            CultureInfo.InvariantCulture,
            "{{\"program_id\":{0},\"program_num\":0,\"nb_streams\":{1},\"tags\":{{{2}}},\"streams\":[{3}]}}",
            id,
            streams.Length,
            bitrate is null ? string.Empty : "\"variant_bitrate\":\"" + bitrate.Value.ToString(CultureInfo.InvariantCulture) + "\"",
            string.Join(',', streams));

    private static string Probe(params string[] programs)
        => "{\"programs\":[" + string.Join(',', programs) + "]}";

    [Fact]
    public void GetMapArguments_MuxedVariants_TakesVideoAndAudioFromTheBestVariant()
    {
        var probe = Probe(
            Program(0, 350000, Video(0, 0, 426, 240), Audio(1, 0)),
            Program(1, 1000000, Video(2, 1, 640, 360), Audio(3, 1)),
            Program(2, 1200000, Video(4, 2, 854, 480), Audio(5, 2)),
            Program(3, 2500000, Video(6, 3, 1280, 720), Audio(7, 3)),
            Program(4, 4300000, Video(8, 4, 1920, 1080), Audio(9, 4)));

        Assert.Equal("-map 0:p:4:v:0 -map 0:p:4:a:0", HlsVariantSelector.GetMapArguments(probe, null));
    }

    [Fact]
    public void GetMapArguments_VariantsOutOfOrder_UsesResolutionNotPosition()
    {
        var probe = Probe(
            Program(0, 4300000, Video(0, 0, 1920, 1080), Audio(1, 0)),
            Program(1, 350000, Video(2, 1, 426, 240), Audio(3, 1)));

        Assert.Equal("-map 0:p:0:v:0 -map 0:p:0:a:0", HlsVariantSelector.GetMapArguments(probe, null));
    }

    [Fact]
    public void GetMapArguments_SameResolution_PrefersHigherBitrate()
    {
        var probe = Probe(
            Program(0, 5054232, Video(0, 0, 1920, 1080), Audio(3, 3)),
            Program(1, 8178040, Video(1, 1, 1920, 1080), Audio(3, 3)),
            Program(2, 6453202, Video(2, 2, 1920, 1080), Audio(3, 3)));

        Assert.Equal("-map 0:p:1:v:0 -map 0:p:1:a:0", HlsVariantSelector.GetMapArguments(probe, null));
    }

    [Fact]
    public void GetMapArguments_SeveralMuxedTracks_RecordsAllWithMostChannelsFirst()
    {
        var probe = Probe(
            Program(0, 3900000, Video(0, 0, 1280, 720), Audio(1, 0, channels: 2), Audio(2, 0, channels: 6)),
            Program(1, 1000000, Video(3, 1, 640, 360), Audio(4, 1, channels: 2), Audio(5, 1, channels: 6)));

        Assert.Equal("-map 0:p:0:v:0 -map 0:p:0:a:1 -map 0:p:0:a:0?", HlsVariantSelector.GetMapArguments(probe, null));
    }

    [Fact]
    public void GetMapArguments_DefaultTrack_ComesFirstEvenWithFewerChannels()
    {
        var probe = Probe(
            Program(0, 3900000, Video(0, 0, 1280, 720), Audio(1, 0, channels: 6), Audio(2, 0, channels: 2, isDefault: true)),
            Program(1, 1000000, Video(3, 1, 640, 360), Audio(4, 1)));

        Assert.Equal("-map 0:p:0:v:0 -map 0:p:0:a:1 -map 0:p:0:a:0?", HlsVariantSelector.GetMapArguments(probe, null));
    }

    [Fact]
    public void GetMapArguments_AudioRenditions_RecordsOnlyTheDefaultRenditionPlusMuxedTracks()
    {
        // As hls.c numbers them: renditions listed before the variants get the lowest indexes.
        var probe = Probe(
            Program(0, 500000, Audio(0, 0), Audio(1, 1, isDefault: true), Video(2, 2, 426, 240), Audio(3, 2)),
            Program(1, 5500000, Audio(0, 0), Audio(1, 1, isDefault: true), Video(4, 3, 1920, 1080), Audio(5, 3, channels: 6), Subtitle(6, 4)));

        Assert.Equal("-map 0:p:1:v:0 -map 0:p:1:a:1 -map 0:p:1:a:2?", HlsVariantSelector.GetMapArguments(probe, null));
    }

    [Fact]
    public void GetMapArguments_AudioRenditionsWithoutMuxedAudio_RecordsOneRendition()
    {
        var probe = Probe(
            Program(0, 1000000, Video(0, 0, 1280, 720), Audio(2, 2, isDefault: true), Audio(3, 3)),
            Program(1, 3000000, Video(1, 1, 1920, 1080), Audio(2, 2, isDefault: true), Audio(3, 3)));

        Assert.Equal("-map 0:p:1:v:0 -map 0:p:1:a:0", HlsVariantSelector.GetMapArguments(probe, null));
    }

    [Fact]
    public void GetMapArguments_StreamsListedOutOfIndexOrder_CountsPositionsByIndex()
    {
        var probe = Probe(
            Program(0, 1, Video(0, 0, 640, 360), Audio(1, 0)),
            Program(1, 2, Audio(9, 1, isDefault: true), Video(2, 1, 1920, 1080), Audio(3, 1)));

        Assert.Equal("-map 0:p:1:v:0 -map 0:p:1:a:1 -map 0:p:1:a:0?", HlsVariantSelector.GetMapArguments(probe, null));
    }

    [Fact]
    public void GetMapArguments_BestVariantHasNoAudioButAnotherHas_KeepsAutomaticSelection()
    {
        var probe = Probe(
            Program(0, 3000000, Video(0, 0, 1280, 720)),
            Program(1, 128000, Audio(1, 1)));

        Assert.Null(HlsVariantSelector.GetMapArguments(probe, null));
    }

    [Fact]
    public void GetMapArguments_NoVariantHasAudio_MapsOnlyVideo()
    {
        var probe = Probe(
            Program(0, 350000, Video(0, 0, 426, 240)),
            Program(1, 4300000, Video(1, 1, 1920, 1080)));

        Assert.Equal("-map 0:p:1:v:0", HlsVariantSelector.GetMapArguments(probe, null));
    }

    [Fact]
    public void GetMapArguments_AttachedPicture_IsNotTreatedAsVideo()
    {
        var probe = Probe(
            Program(0, 64000, Video(0, 0, 3000, 3000, attachedPic: true), Audio(1, 0)),
            Program(1, 4300000, Video(2, 1, 1280, 720), Audio(3, 1)));

        Assert.Equal("-map 0:p:1:v:0 -map 0:p:1:a:0", HlsVariantSelector.GetMapArguments(probe, null));
    }

    [Fact]
    public void GetMapArguments_MissingBitrate_StillSelectsByResolution()
    {
        var probe = Probe(
            Program(0, null, Video(0, 0, 640, 360), Audio(1, 0)),
            Program(1, null, Video(2, 1, 1280, 720), Audio(3, 1)));

        Assert.Equal("-map 0:p:1:v:0 -map 0:p:1:a:0", HlsVariantSelector.GetMapArguments(probe, null));
    }

    [Fact]
    public void GetMapArguments_AudioOnlyVariants_KeepsAutomaticSelection()
    {
        var probe = Probe(
            Program(0, 64000, Audio(0, 0)),
            Program(1, 128000, Audio(1, 1)));

        Assert.Null(HlsVariantSelector.GetMapArguments(probe, null));
    }

    [Fact]
    public void GetMapArguments_SingleProgram_KeepsAutomaticSelection()
    {
        Assert.Null(HlsVariantSelector.GetMapArguments(Probe(Program(0, 4300000, Video(0, 0, 1920, 1080), Audio(1, 0))), null));
    }

    [Fact]
    public void GetMapArguments_MissingStreamIdsAndNoPlaylist_RecordsOnlyThePreferredAudio()
        => Assert.Equal("-map 0:p:1:v:0 -map 0:p:1:a:1", HlsVariantSelector.GetMapArguments(ProbeWithoutIds, null));

    [Fact]
    public void GetMapArguments_MissingStreamIdsMuxedVariant_RecordsAllTracks()
    {
        const string Master = "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=800000,RESOLUTION=640x360\nlow.m3u8\n#EXT-X-STREAM-INF:BANDWIDTH=5000000,RESOLUTION=1920x1080\nhigh.m3u8\n";

        Assert.Equal("-map 0:p:1:v:0 -map 0:p:1:a:1 -map 0:p:1:a:0?", HlsVariantSelector.GetMapArguments(ProbeWithoutIds, Master));
    }

    [Fact]
    public void GetMapArguments_MissingStreamIdsAudioGroup_RecordsOnlyThePreferredRendition()
    {
        const string Master = "#EXTM3U\n#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID=\"aud\",NAME=\"en\",URI=\"en.m3u8\"\n"
            + "#EXT-X-STREAM-INF:BANDWIDTH=800000,AUDIO=\"aud\"\nlow.m3u8\n#EXT-X-STREAM-INF:BANDWIDTH=5000000,AUDIO=\"aud\"\nhigh.m3u8\n";

        Assert.Equal("-map 0:p:1:v:0 -map 0:p:1:a:1", HlsVariantSelector.GetMapArguments(ProbeWithoutIds, Master));
    }

    [Fact]
    public void GetMapArguments_MissingStreamIdsInBandAudioGroup_RecordsAllTracks()
    {
        const string Master = "#EXTM3U\n#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID=\"aud\",NAME=\"en\",DEFAULT=YES\n#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID=\"aud\",NAME=\"es\"\n"
            + "#EXT-X-STREAM-INF:BANDWIDTH=800000,AUDIO=\"aud\"\nlow.m3u8\n#EXT-X-STREAM-INF:BANDWIDTH=5000000,AUDIO=\"aud\"\nhigh.m3u8\n";

        Assert.Equal("-map 0:p:1:v:0 -map 0:p:1:a:1 -map 0:p:1:a:0?", HlsVariantSelector.GetMapArguments(ProbeWithoutIds, Master));
    }

    [Fact]
    public void GetMapArguments_MissingStreamIdsQuotedAttributeText_IsNotTakenAsAnAttribute()
    {
        const string Master = "#EXTM3U\n#EXT-X-MEDIA:NAME=\"English,TYPE=VIDEO\",TYPE=AUDIO,GROUP-ID=\"aud\",URI=\"en.m3u8\"\n"
            + "#EXT-X-STREAM-INF:BANDWIDTH=800000,AUDIO=\"aud\"\nlow.m3u8\n#EXT-X-STREAM-INF:BANDWIDTH=5000000,AUDIO=\"aud\"\nhigh.m3u8\n";

        Assert.Equal("-map 0:p:1:v:0 -map 0:p:1:a:1", HlsVariantSelector.GetMapArguments(ProbeWithoutIds, Master));
    }

    [Fact]
    public void GetMapArguments_MissingStreamIdsAbsoluteRenditionUri_IsSeenAsSeparatePlaylist()
    {
        const string Master = "#EXTM3U\n#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID=\"aud\",URI=\"https://cdn.example/en.m3u8\",NAME=\"en\"\n"
            + "#EXT-X-STREAM-INF:BANDWIDTH=800000,AUDIO=\"aud\"\nlow.m3u8\n#EXT-X-STREAM-INF:BANDWIDTH=5000000,AUDIO=\"aud\"\nhigh.m3u8\n";

        Assert.Equal("-map 0:p:1:v:0 -map 0:p:1:a:1", HlsVariantSelector.GetMapArguments(ProbeWithoutIds, Master));
    }

    [Fact]
    public void GetMapArguments_UnavailableStreamIds_AreTreatedAsMissing()
        => Assert.Equal(
            "-map 0:p:1:v:0 -map 0:p:1:a:1",
            HlsVariantSelector.GetMapArguments(ProbeWithoutIds.Replace("\"codec_type\"", "\"id\":\"N/A\",\"codec_type\"", StringComparison.Ordinal), null));

    [Fact]
    public void GetMapArguments_Null_KeepsAutomaticSelection()
    {
        Assert.Null(HlsVariantSelector.GetMapArguments(null, null));
    }

    [Fact]
    public void HasMultipleVariants_Null_IsFalse()
    {
        Assert.False(HlsVariantSelector.HasMultipleVariants(null));
    }

    [Theory]
    [InlineData("{\"programs\":[]}")]
    [InlineData("{}")]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"programs\":{}}")]
    [InlineData("{\"programs\":[{\"program_id\":0,\"tags\":{\"variant_bitrate\":1},\"streams\":[{\"index\":0,\"codec_type\":1}]},{\"program_id\":1}]}")]
    public void GetMapArguments_NothingToChooseFrom_KeepsAutomaticSelection(string probe)
    {
        Assert.Null(HlsVariantSelector.GetMapArguments(probe, null));
    }

    [Theory]
    [InlineData("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1\na.m3u8\n#EXT-X-STREAM-INF:BANDWIDTH=2\nb.m3u8\n", true)]
    [InlineData("#EXTM3U\r\n#EXT-X-STREAM-INF:BANDWIDTH=1\r\na.m3u8\r\n#EXT-X-STREAM-INF:BANDWIDTH=2\r\nb.m3u8\r\n", true)]
    [InlineData("#EXTM3U\n#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID=\"a\",URI=\"en.m3u8\"\n#EXT-X-STREAM-INF:BANDWIDTH=1,AUDIO=\"a\"\nv.m3u8\n", false)]
    [InlineData("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1\nv.m3u8\n#EXT-X-I-FRAME-STREAM-INF:BANDWIDTH=1,URI=\"i.m3u8\"\n", false)]
    [InlineData("#EXTM3U\n#EXT-X-TARGETDURATION:6\n#EXTINF:6,\nseg0.ts\n", false)]
    [InlineData("", false)]
    public void HasMultipleVariants_CountsVariantStreams(string playlist, bool expected)
    {
        Assert.Equal(expected, HlsVariantSelector.HasMultipleVariants(playlist));
    }

    [Fact]
    public void GetProbeArguments_RequestsProgramsAsJson()
    {
        Assert.Equal(
            "-v error -analyzeduration 5000000 -show_programs -of json -i \"https://example.com/master.m3u8\"",
            HlsVariantSelector.GetProbeArguments("https://example.com/master.m3u8", 5000000));
    }

    [Fact]
    public void GetProbeArguments_EscapesThePath()
    {
        Assert.Equal(
            "-v error -analyzeduration 5000000 -show_programs -of json -i \"/tv/Heroes\\\" Feast/master.m3u8\"",
            HlsVariantSelector.GetProbeArguments("/tv/Heroes\" Feast/master.m3u8", 5000000));
    }

    [Fact]
    public void GetProbeArguments_InputArguments_GoBeforeTheInput()
    {
        Assert.Equal(
            "-v error -user_agent \"Agent\" -analyzeduration 5000000 -show_programs -of json -i \"https://example.com/master.m3u8\"",
            HlsVariantSelector.GetProbeArguments("https://example.com/master.m3u8", 5000000, "-user_agent \"Agent\""));
    }

    [Theory]
    [InlineData("5.0", "-seg_format_options merge_pmt_versions=1")]
    [InlineData("8.1.3", "-seg_format_options merge_pmt_versions=1")]
    [InlineData("4.4", null)]
    [InlineData(null, null)]
    public void GetSegmentDemuxerArguments_NeedsFfmpeg5(string? version, string? expected)
        => Assert.Equal(expected, HlsVariantSelector.GetSegmentDemuxerArguments(version is null ? null : Version.Parse(version)));
}
