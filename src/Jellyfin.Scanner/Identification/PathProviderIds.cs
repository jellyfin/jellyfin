using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using MediaBrowser.Common.Providers;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Scanner.Identification;

/// <summary>
/// Reads provider IDs from file and folder names, such as <c>Up (2009) [tmdbid=14160]</c>.
/// </summary>
internal static partial class PathProviderIds
{
    private static readonly Dictionary<string, string> _providers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["imdb"] = nameof(MetadataProvider.Imdb),
        ["imdbid"] = nameof(MetadataProvider.Imdb),
        ["tmdb"] = nameof(MetadataProvider.Tmdb),
        ["tmdbid"] = nameof(MetadataProvider.Tmdb),
        ["tvdb"] = nameof(MetadataProvider.Tvdb),
        ["tvdbid"] = nameof(MetadataProvider.Tvdb),
        ["tvmazeid"] = nameof(MetadataProvider.TvMaze),
        ["anidbid"] = "AniDB",
        ["anilistid"] = "AniList",
        ["anisearchid"] = "AniSearch"
    };

    /// <summary>
    /// Reads the provider IDs from one or more names.
    /// </summary>
    /// <param name="names">The names. If several contain an ID of the same provider, the first one counts.</param>
    /// <returns>The IDs, keyed by provider name.</returns>
    public static IReadOnlyDictionary<string, string> Read(params IEnumerable<string> names)
    {
        var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            foreach (Match match in AttributeRegex().Matches(name))
            {
                var id = match.Groups["id"].Value.Trim();
                if (id.Length > 0)
                {
                    ids.TryAdd(_providers[match.Groups["provider"].Value], id);
                }
            }

            // IMDb IDs are distinctive enough to be accepted without a label.
            if (ProviderIdParsers.TryFindImdbId(name, out var imdbId))
            {
                ids.TryAdd(nameof(MetadataProvider.Imdb), imdbId.ToString());
            }
        }

        return ids;
    }

    [GeneratedRegex(
        @"\[(?<provider>(imdb|tmdb|tvdb)(id)?|(tvmaze|anidb|anilist|anisearch)id)[=-](?<id>[^\]]+)\]|\((?<provider>(imdb|tmdb|tvdb)(id)?|(tvmaze|anidb|anilist|anisearch)id)[=-](?<id>[^)]+)\)|\{(?<provider>(imdb|tmdb|tvdb)(id)?|(tvmaze|anidb|anilist|anisearch)id)[=-](?<id>[^}]+)\}",
        RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture)]
    private static partial Regex AttributeRegex();
}
