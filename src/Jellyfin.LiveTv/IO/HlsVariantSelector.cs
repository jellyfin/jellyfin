using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Jellyfin.Extensions;

namespace Jellyfin.LiveTv.IO;

/// <summary>
/// Picks the video and audio of a single HLS variant to record.
/// </summary>
/// <remarks>
/// FFmpeg exposes each variant as a program but selects audio without regard to program, so it
/// can pair the best video with the first variant's audio. The demuxer then reads two playlists,
/// always from the one with the lower next timestamp, and when the source resets its timestamps
/// one playlist starves until its segments expire, dropping video from the recording.
/// </remarks>
internal static partial class HlsVariantSelector
{
    private const string VariantTag = "#EXT-X-STREAM-INF";

    // A single variant can't be mixed with another, so probing it would only cost time.
    public static bool HasMultipleVariants(string? playlist)
    {
        if (string.IsNullOrEmpty(playlist))
        {
            return false;
        }

        var count = 0;
        using var reader = new StringReader(playlist);
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith(VariantTag, StringComparison.Ordinal) && ++count > 1)
            {
                return true;
            }
        }

        return false;
    }

    // Some sources change the PIDs of their MPEG-TS segments mid-stream (around ad breaks). Without
    // merging, ffmpeg treats them as new streams and the recording silently drops them until the
    // PIDs change back. seg_format_options needs FFmpeg 5.0.
    public static string? GetSegmentDemuxerArguments(Version? encoderVersion)
        => encoderVersion is not null && encoderVersion >= new Version(5, 0)
            ? "-seg_format_options merge_pmt_versions=1"
            : null;

    public static string GetProbeArguments(string inputPath, long analyzeDurationMicroseconds, string? inputArguments = null)
        => string.Format(
            CultureInfo.InvariantCulture,
            "-v error {0}-analyzeduration {1} -show_programs -of json -i \"{2}\"",
            string.IsNullOrEmpty(inputArguments) ? string.Empty : inputArguments + " ",
            analyzeDurationMicroseconds,
            inputPath.EscapeProcessArgument());

    // Returns null to leave stream selection to ffmpeg.
    public static string? GetMapArguments(string? probeJson, string? playlist)
    {
        if (string.IsNullOrWhiteSpace(probeJson))
        {
            return null;
        }

        List<Program> programs;
        try
        {
            programs = ParsePrograms(probeJson);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }

        if (programs.Count < 2)
        {
            return null;
        }

        var best = programs
            .Where(p => p.Video is not null)
            .OrderByDescending(p => p.Video!.Pixels)
            .ThenByDescending(p => p.Bitrate)
            .ThenBy(p => p.Id)
            .FirstOrDefault();

        // Audio that only another variant carries would be lost; ffmpeg's own choice keeps it.
        if (best is null || (best.Audio.Count == 0 && programs.Any(p => p.Audio.Count > 0)))
        {
            return null;
        }

        // The video and preferred audio maps are required: if the source changed since the probe,
        // ffmpeg fails at once and the recorder falls back to automatic selection.
        var map = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"-map 0:p:{best.Id}:v:{best.Video!.Position}");
        var videoSource = best.Video.SourceId;
        var muxedWithoutIds = videoSource is null && IsAudioMuxed(playlist, best.Id);

        if (best.Audio.Count > 0)
        {
            // Rank like ffmpeg's automatic selection: default disposition, then most channels.
            var preferred = best.Audio.OrderByDescending(a => a.IsDefault).ThenByDescending(a => a.Channels).First();
            map.Append(CultureInfo.InvariantCulture, $" -map 0:p:{best.Id}:a:{preferred.Position}");

            // Tracks muxed with the video come from the same playlist, so they add no download.
            // ffprobe reports stream ids for HLS only from FFmpeg 8.1. Without them, the master
            // playlist says whether the variant's audio is all in its own playlist.
            foreach (var audio in best.Audio.Where(a => a != preferred
                && (videoSource is null ? muxedWithoutIds && a.SourceId is null : a.SourceId == videoSource)))
            {
                map.Append(CultureInfo.InvariantCulture, $" -map 0:p:{best.Id}:a:{audio.Position}?");
            }
        }

        return map.ToString();
    }

    // Program n is the nth variant of the master playlist. Its audio is muxed when it names no audio
    // group, or when no rendition of its group has a playlist of its own.
    private static bool IsAudioMuxed(string? playlist, int programId)
    {
        if (string.IsNullOrEmpty(playlist))
        {
            return false;
        }

        var lines = playlist.Split('\n', StringSplitOptions.TrimEntries);
        var variant = lines.Where(l => l.StartsWith(VariantTag, StringComparison.Ordinal)).ElementAtOrDefault(programId);
        if (variant is null)
        {
            return false;
        }

        var group = GetAttribute(variant, "AUDIO");
        return group is null
            || !lines.Any(l => l.StartsWith("#EXT-X-MEDIA:", StringComparison.Ordinal)
                && string.Equals(GetAttribute(l, "TYPE"), "AUDIO", StringComparison.Ordinal)
                && string.Equals(GetAttribute(l, "GROUP-ID"), group, StringComparison.Ordinal)
                && GetAttribute(l, "URI") is not null);
    }

    // One NAME=value attribute of a tag line such as #EXT-X-MEDIA:TYPE=AUDIO,URI="a.m3u8". \G makes each
    // match start where the previous one ended, so the attributes are consumed in order and a comma or
    // NAME= inside a quoted value can never start a match.
    [GeneratedRegex("\\G(?:^[^:]*:|,)([A-Z0-9-]+)=(\"[^\"]*\"|[^,]*)")]
    private static partial Regex AttributeRegex();

    private static string? GetAttribute(string line, string name)
    {
        foreach (Match match in AttributeRegex().Matches(line))
        {
            if (string.Equals(match.Groups[1].Value, name, StringComparison.Ordinal))
            {
                return match.Groups[2].Value.Trim('"');
            }
        }

        return null;
    }

    private static List<Program> ParsePrograms(string probeJson)
    {
        var programs = new List<Program>();
        using var document = JsonDocument.Parse(probeJson);
        if (!document.RootElement.TryGetProperty("programs", out var programsElement)
            || programsElement.ValueKind != JsonValueKind.Array)
        {
            return programs;
        }

        foreach (var programElement in programsElement.EnumerateArray())
        {
            if (!programElement.TryGetProperty("program_id", out var idElement)
                || !idElement.TryGetInt32(out var id))
            {
                continue;
            }

            var program = new Program(id, GetBitrate(programElement));

            // Stream specifiers such as p:4:a:1 count a program's streams in index order.
            var streams = programElement.TryGetProperty("streams", out var streamsElement) && streamsElement.ValueKind == JsonValueKind.Array
                ? streamsElement.EnumerateArray().OrderBy(s => GetInt(s, "index")).ToList()
                : new List<JsonElement>();

            var videoPosition = 0;
            foreach (var stream in streams)
            {
                var codecType = GetString(stream, "codec_type");

                // The HLS demuxer sets a stream's id to the index of the playlist it came from.
                var sourceId = GetString(stream, "id") is { } streamId && !string.Equals(streamId, "N/A", StringComparison.Ordinal) ? streamId : null;
                if (string.Equals(codecType, "video", StringComparison.Ordinal))
                {
                    var video = new VideoStream(videoPosition++, (long)GetInt(stream, "width") * GetInt(stream, "height"), sourceId);
                    if (!GetDisposition(stream, "attached_pic") && (program.Video is null || video.Pixels > program.Video.Pixels))
                    {
                        program.Video = video;
                    }
                }
                else if (string.Equals(codecType, "audio", StringComparison.Ordinal))
                {
                    program.Audio.Add(new AudioStream(program.Audio.Count, GetDisposition(stream, "default"), GetInt(stream, "channels"), sourceId));
                }
            }

            programs.Add(program);
        }

        return programs;
    }

    private static long GetBitrate(JsonElement programElement)
        => programElement.TryGetProperty("tags", out var tags)
            && tags.ValueKind == JsonValueKind.Object
            && long.TryParse(GetString(tags, "variant_bitrate"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? value
                : 0;

    private static string? GetString(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int GetInt(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var result)
            ? result
            : 0;

    private static bool GetDisposition(JsonElement stream, string name)
        => stream.TryGetProperty("disposition", out var disposition)
            && disposition.ValueKind == JsonValueKind.Object
            && GetInt(disposition, name) == 1;

    private sealed record VideoStream(int Position, long Pixels, string? SourceId);

    private sealed record AudioStream(int Position, bool IsDefault, int Channels, string? SourceId);

    private sealed class Program(int id, long bitrate)
    {
        public int Id { get; } = id;

        public long Bitrate { get; } = bitrate;

        public VideoStream? Video { get; set; }

        public List<AudioStream> Audio { get; } = new();
    }
}
