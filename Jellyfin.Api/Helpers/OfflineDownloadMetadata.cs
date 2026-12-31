using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;

namespace Jellyfin.Api.Helpers;

/// <summary>
/// Builds FFmpeg MP4 metadata arguments from Jellyfin library items for offline downloads.
/// </summary>
public static class OfflineDownloadMetadata
{
    /// <summary>
    /// Maximum character length for a single embedded metadata value to keep FFmpeg command lines bounded.
    /// </summary>
    public const int MaxValueLength = 4096;

    /// <summary>
    /// Builds standard MP4 metadata key/value pairs for a Jellyfin <see cref="BaseItem"/>.
    /// </summary>
    /// <param name="item">The library item being exported.</param>
    /// <returns>An ordered list of sanitized FFmpeg metadata key/value pairs.</returns>
    public static IReadOnlyList<KeyValuePair<string, string>> BuildMetadataTags(BaseItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        var tags = new List<KeyValuePair<string, string>>();

        AddTag(tags, "title", item.Name);

        var date = item.PremiereDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            ?? item.ProductionYear?.ToString(CultureInfo.InvariantCulture);
        AddTag(tags, "date", date);

        if (item.ProductionYear.HasValue)
        {
            AddTag(tags, "year", item.ProductionYear.Value.ToString(CultureInfo.InvariantCulture));
        }

        AddTag(tags, "synopsis", item.Overview);

        var description = !string.IsNullOrWhiteSpace(item.Tagline) ? item.Tagline : item.Overview;
        AddTag(tags, "description", description);

        if (item.Genres is { Length: > 0 })
        {
            var genres = string.Join(", ", item.Genres.Where(g => !string.IsNullOrWhiteSpace(g)).Select(g => g.Trim()));
            AddTag(tags, "genre", genres);
        }

        if (item.Studios is { Length: > 0 })
        {
            var studio = item.Studios.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
            AddTag(tags, "network", studio);
        }

        if (item is Episode episode)
        {
            var seriesName = !string.IsNullOrWhiteSpace(episode.SeriesName)
                ? episode.SeriesName
                : episode.FindSeriesName();
            AddTag(tags, "show", seriesName);

            var seasonNumber = episode.ParentIndexNumber ?? episode.AiredSeasonNumber;
            if (seasonNumber.HasValue)
            {
                AddTag(tags, "season_number", seasonNumber.Value.ToString(CultureInfo.InvariantCulture));
            }

            if (episode.IndexNumber.HasValue)
            {
                AddTag(tags, "episode_sort", episode.IndexNumber.Value.ToString(CultureInfo.InvariantCulture));
            }

            if (seasonNumber.HasValue && episode.IndexNumber.HasValue)
            {
                AddTag(
                    tags,
                    "episode_id",
                    string.Create(CultureInfo.InvariantCulture, $"S{seasonNumber.Value:D2}E{episode.IndexNumber.Value:D2}"));
            }

            AddTag(tags, "media_type", "10");
        }
        else if (item is Movie)
        {
            AddTag(tags, "media_type", "9");
        }

        return tags;
    }

    /// <summary>
    /// Formats FFmpeg <c>-metadata</c> command-line arguments for a Jellyfin <see cref="BaseItem"/>.
    /// </summary>
    /// <param name="item">The library item being exported.</param>
    /// <returns>A leading-space-prefixed FFmpeg argument fragment, or an empty string if no metadata is available.</returns>
    public static string BuildFfmpegMetadataArguments(BaseItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        var tags = BuildMetadataTags(item);
        if (tags.Count == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        foreach (var tag in tags)
        {
            builder.Append(" -metadata ");
            AppendQuotedArgument(builder, tag.Key + "=" + tag.Value);
        }

        return builder.ToString();
    }

    private static void AddTag(List<KeyValuePair<string, string>> tags, string key, string? rawValue)
    {
        var sanitized = SanitizeValue(rawValue);
        if (sanitized is not null)
        {
            tags.Add(new KeyValuePair<string, string>(key, sanitized));
        }
    }

    private static string? SanitizeValue(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var builder = new StringBuilder(Math.Min(value.Length, MaxValueLength));
        var previousWasWhitespace = false;

        foreach (var ch in value)
        {
            if (builder.Length >= MaxValueLength)
            {
                break;
            }

            if (ch == '\r' || ch == '\n' || ch == '\t')
            {
                if (!previousWasWhitespace && builder.Length > 0)
                {
                    builder.Append(' ');
                    previousWasWhitespace = true;
                }

                continue;
            }

            if (char.IsControl(ch))
            {
                continue;
            }

            builder.Append(ch);
            previousWasWhitespace = ch == ' ';
        }

        var result = builder.ToString().Trim();
        return result.Length == 0 ? null : result;
    }

    private static void AppendQuotedArgument(StringBuilder builder, string value)
    {
        builder.Append('"');
        var backslashes = 0;

        foreach (var ch in value)
        {
            if (ch == '\\')
            {
                backslashes++;
                continue;
            }

            if (ch == '"')
            {
                builder.Append('\\', (backslashes * 2) + 1);
                builder.Append('"');
                backslashes = 0;
                continue;
            }

            if (backslashes > 0)
            {
                builder.Append('\\', backslashes);
                backslashes = 0;
            }

            builder.Append(ch);
        }

        if (backslashes > 0)
        {
            builder.Append('\\', backslashes * 2);
        }

        builder.Append('"');
    }
}
