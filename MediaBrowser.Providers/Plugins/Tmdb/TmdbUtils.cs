using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Model.Entities;
using TMDbLib.Objects.General;
using TMDbLib.Objects.Search;
using TMDbLib.Objects.TvShows;
using PersonInfo = MediaBrowser.Controller.Entities.PersonInfo;

namespace MediaBrowser.Providers.Plugins.Tmdb
{
    /// <summary>
    /// Utilities for the TMDb provider.
    /// </summary>
    public static partial class TmdbUtils
    {
        /// <summary>
        /// URL of the TMDb instance to use.
        /// </summary>
        public const string BaseTmdbUrl = "https://www.themoviedb.org/";

        /// <summary>
        /// Name of the provider.
        /// </summary>
        public const string ProviderName = "TheMovieDb";

        /// <summary>
        /// API key to use when performing an API call.
        /// </summary>
        public const string ApiKey = "4219e299c89411838049ab0dab19ebd5";

        /// <summary>
        /// The image size representing the unscaled image as served by TMDb.
        /// </summary>
        public const string OriginalImageSize = "original";

        private const int TitleExactScore = 8;
        private const int TitlePrefixScore = 4;
        private const int YearScore = 2;

        /// <summary>
        /// The crew types to keep.
        /// </summary>
        public static readonly string[] WantedCrewTypes =
        {
            PersonType.Director,
            PersonType.Writer,
            PersonType.Producer
        };

        /// <summary>
        /// The crew kinds to keep.
        /// </summary>
        public static readonly PersonKind[] WantedCrewKinds =
        {
            PersonKind.Director,
            PersonKind.Writer,
            PersonKind.Producer
        };

        /// <summary>
        /// Writing jobs to keep.
        /// </summary>
        private static readonly FrozenSet<string> _writerJobs = new[]
        {
            "writer",
            "screenplay",
            "novel"
        }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Everything that is not a letter, a number or a combining mark separates two search terms. The
        /// interpunct is kept because TMDb uses it inside titles such as "WALL·E", where it matches better
        /// than a space does.
        /// </summary>
        [GeneratedRegex(@"[^\p{L}\p{N}\p{M}·]+")]
        private static partial Regex NonSearchTermRegex();

        /// <summary>
        /// As <see cref="NonSearchTermRegex"/>, but the interpunct is a separator too, so a "WALL-E" folder
        /// and the "WALL·E" title TMDb returns compare equal.
        /// </summary>
        [GeneratedRegex(@"[^\p{L}\p{N}\p{M}]+")]
        private static partial Regex NonComparableRegex();

        /// <summary>
        /// Gets the TMDb id of an item, if it has one TMDb can be queried with.
        /// </summary>
        /// <param name="instance">The item.</param>
        /// <param name="tmdbId">The TMDb id.</param>
        /// <returns><c>true</c> if the item has a usable TMDb id; otherwise, <c>false</c>.</returns>
        public static bool TryGetTmdbId(this IHasProviderIds instance, out int tmdbId)
        {
            instance.TryGetProviderId(MetadataProvider.Tmdb, out var value);

            return TryParseTmdbId(value, out tmdbId);
        }

        /// <summary>
        /// Parses a TMDb id.
        /// </summary>
        /// <param name="value">The stored id.</param>
        /// <param name="tmdbId">The TMDb id.</param>
        /// <returns><c>true</c> if the value is a usable TMDb id; otherwise, <c>false</c>.</returns>
        public static bool TryParseTmdbId(string? value, out int tmdbId)
        {
            // Another provider can have filed one of its own ids under the TMDb key, e.g. an IMDb person
            // id. Reporting that as "no id" lets the caller fall back to a search and repair the id,
            // instead of throwing on every refresh of the item.
            return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out tmdbId) && tmdbId > 0;
        }

        /// <summary>
        /// Sets a numeric external id reported by TMDb, skipping the zero TMDb sends for "no id".
        /// </summary>
        /// <param name="instance">The item.</param>
        /// <param name="provider">The provider the id belongs to.</param>
        /// <param name="value">The id.</param>
        /// <returns><c>true</c> if the id was set; otherwise, <c>false</c>.</returns>
        public static bool TrySetProviderId(this IHasProviderIds instance, MetadataProvider provider, int? value)
            => value > 0 && instance.TrySetProviderId(provider, value.Value.ToString(CultureInfo.InvariantCulture));

        /// <summary>
        /// Cleans the name according to TMDb requirements.
        /// </summary>
        /// <param name="name">The name of the entity.</param>
        /// <returns>The cleaned name, or an empty string if there was nothing to clean.</returns>
        public static string CleanName(string? name)
        {
            // TMDb expects a space separated list of words make sure that is the case
            return string.IsNullOrEmpty(name)
                ? string.Empty
                : NonSearchTermRegex().Replace(name, " ").Trim();
        }

        /// <summary>
        /// Reduces a title to the form used to compare a local name against a TMDb search result.
        /// </summary>
        /// <remarks>
        /// German umlauts are expanded to the ASCII digraphs file names spell them with, so
        /// "Die Brücke" and "Die Bruecke" compare equal.
        /// </remarks>
        /// <param name="title">The title to normalize.</param>
        /// <returns>The normalized title, or an empty string if there was nothing to normalize.</returns>
        public static string NormalizeTitle(string? title)
        {
            return string.IsNullOrEmpty(title)
                ? string.Empty
                : NonComparableRegex().Replace(ExpandUmlauts(title), " ").Trim().ToLowerInvariant();
        }

        /// <summary>
        /// Gets the spelling of a name in which ASCII digraphs standing in for German umlauts
        /// ("ae", "oe" and "ue") are written as the letters they represent.
        /// </summary>
        /// <remarks>
        /// TMDb matches titles without their diacritics but not their digraph spellings, so a file
        /// named "Die.Bruecke.1959" finds nothing while "Die Brücke" resolves. Every digraph is
        /// replaced at once, so a lookup costs at most one extra search request. The eszett is left
        /// alone: TMDb already folds it, and "ss" is far too common in ordinary titles. The name
        /// itself is never returned.
        /// </remarks>
        /// <param name="name">The name to respell.</param>
        /// <returns>The respelled name, or <c>null</c> when the name holds no digraph.</returns>
        public static string? GetUmlautSearchName(string? name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return null;
            }

            var digraphs = new List<(int Start, char Umlaut)>();
            for (var i = 0; i < name.Length - 1; i++)
            {
                var umlaut = GetUmlaut(name[i], name[i + 1]);
                if (umlaut != '\0')
                {
                    digraphs.Add((i, umlaut));

                    // The 'e' of a digraph cannot start another one.
                    i++;
                }
            }

            return digraphs.Count == 0 ? null : ReplaceDigraphs(name, digraphs);
        }

        /// <summary>
        /// Searches again with the umlaut spelling of a name when the results TMDb returned do not
        /// hold the name itself.
        /// </summary>
        /// <typeparam name="T">The type of the search results.</typeparam>
        /// <param name="results">The results of the search with the name as given, if any.</param>
        /// <param name="name">The name searched for.</param>
        /// <param name="parsedName">The parsed name of the local item.</param>
        /// <param name="searchAsync">Searches TMDb for one name.</param>
        /// <param name="hasTitleMatch">Determines whether results hold the name searched for.</param>
        /// <returns>The umlaut spelling results when they hold the name, the given results otherwise.</returns>
        public static async Task<IReadOnlyList<T>?> SearchWithUmlautFallbackAsync<T>(
            IReadOnlyList<T>? results,
            string name,
            string? parsedName,
            Func<string, Task<IReadOnlyList<T>?>> searchAsync,
            Func<IReadOnlyList<T>?, string?, bool> hasTitleMatch)
        {
            if (hasTitleMatch(results, parsedName))
            {
                return results;
            }

            var umlautName = GetUmlautSearchName(name);
            if (umlautName is null)
            {
                return results;
            }

            var umlautResults = await searchAsync(umlautName).ConfigureAwait(false);
            return hasTitleMatch(umlautResults, parsedName) ? umlautResults : results;
        }

        /// <summary>
        /// Determines whether any of the search results has a title that is the name searched for.
        /// </summary>
        /// <param name="results">The search results, in the order TMDb returned them.</param>
        /// <param name="name">The parsed name of the local item.</param>
        /// <returns><c>true</c> if a result title matches the name; otherwise, <c>false</c>.</returns>
        public static bool HasTitleMatch(IReadOnlyList<SearchMovie>? results, string? name)
        {
            return HasTitleMatch(results, name, static movie => movie.Title, static movie => movie.OriginalTitle);
        }

        /// <summary>
        /// Determines whether any of the search results has a title that is the name searched for.
        /// </summary>
        /// <param name="results">The search results, in the order TMDb returned them.</param>
        /// <param name="name">The parsed name of the local item.</param>
        /// <returns><c>true</c> if a result title matches the name; otherwise, <c>false</c>.</returns>
        public static bool HasTitleMatch(IReadOnlyList<SearchTv>? results, string? name)
        {
            return HasTitleMatch(results, name, static series => series.Name, static series => series.OriginalName);
        }

        private static bool HasTitleMatch<T>(
            IReadOnlyList<T>? results,
            string? name,
            Func<T, string?> titleSelector,
            Func<T, string?> originalTitleSelector)
            where T : class
        {
            var normalizedName = NormalizeTitle(name);
            if (results is null || normalizedName.Length == 0)
            {
                return false;
            }

            foreach (var result in results)
            {
                if (ScoreTitle(normalizedName, titleSelector(result)) > 0
                    || ScoreTitle(normalizedName, originalTitleSelector(result)) > 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static string ExpandUmlauts(string value)
        {
            var builder = new StringBuilder(value.Length);
            foreach (var character in value)
            {
                switch (character)
                {
                    case 'ä' or 'Ä':
                        builder.Append("ae");
                        break;
                    case 'ö' or 'Ö':
                        builder.Append("oe");
                        break;
                    case 'ü' or 'Ü':
                        builder.Append("ue");
                        break;
                    case 'ß' or 'ẞ':
                        builder.Append("ss");
                        break;
                    default:
                        builder.Append(character);
                        break;
                }
            }

            return builder.ToString();
        }

        private static char GetUmlaut(char first, char second)
        {
            if (second is not ('e' or 'E'))
            {
                return '\0';
            }

            var umlaut = char.ToLowerInvariant(first) switch
            {
                'a' => 'ä',
                'o' => 'ö',
                'u' => 'ü',
                _ => '\0'
            };

            return char.IsUpper(first) ? char.ToUpperInvariant(umlaut) : umlaut;
        }

        private static string ReplaceDigraphs(string name, IReadOnlyList<(int Start, char Umlaut)> digraphs)
        {
            var builder = new StringBuilder(name.Length);
            var next = 0;
            foreach (var (start, umlaut) in digraphs)
            {
                builder.Append(name, next, start - next);
                builder.Append(umlaut);
                next = start + 2;
            }

            builder.Append(name, next, name.Length - next);
            return builder.ToString();
        }

        /// <summary>
        /// Picks the movie search result that best matches the name and year an item was looked up by.
        /// </summary>
        /// <param name="results">The search results, in the order TMDb returned them.</param>
        /// <param name="name">The parsed name of the local item.</param>
        /// <param name="year">The year of the local item, or 0 if it is unknown.</param>
        /// <returns>The best match, or <c>null</c> if there were no results.</returns>
        public static SearchMovie? FindBestMatch(IReadOnlyList<SearchMovie>? results, string? name, int year)
        {
            return FindBestMatch(
                results,
                name,
                year,
                static movie => movie.Title,
                static movie => movie.OriginalTitle,
                static movie => movie.ReleaseDate);
        }

        /// <summary>
        /// Picks the series search result that best matches the name and year an item was looked up by.
        /// </summary>
        /// <param name="results">The search results, in the order TMDb returned them.</param>
        /// <param name="name">The parsed name of the local item.</param>
        /// <param name="year">The year of the local item, or 0 if it is unknown.</param>
        /// <returns>The best match, or <c>null</c> if there were no results.</returns>
        public static SearchTv? FindBestMatch(IReadOnlyList<SearchTv>? results, string? name, int year)
        {
            return FindBestMatch(
                results,
                name,
                year,
                static series => series.Name,
                static series => series.OriginalName,
                static series => series.FirstAirDate);
        }

        /// <summary>
        /// Picks the search result that best matches the name and year an item was looked up by.
        /// </summary>
        /// <remarks>
        /// TMDb's year parameter only nudges relevance, it does not filter, so the first hit is regularly a
        /// different film or show that happens to share the title - searching for "Mulan" with year 2020
        /// returns the 1998 film first. A title that matches outranks one that does not, and the year only
        /// separates candidates that are otherwise equally good. When nothing matches at all TMDb's own
        /// ordering is kept, so a name that needs fuzzy matching, such as "A Christmas No. 1" for
        /// "A Christmas Number One", still resolves.
        /// </remarks>
        private static T? FindBestMatch<T>(
            IReadOnlyList<T>? results,
            string? name,
            int year,
            Func<T, string?> titleSelector,
            Func<T, string?> originalTitleSelector,
            Func<T, DateTime?> releaseDateSelector)
            where T : class
        {
            if (results is null || results.Count == 0)
            {
                return null;
            }

            var normalizedName = NormalizeTitle(name);
            if (normalizedName.Length == 0)
            {
                return results[0];
            }

            var best = results[0];
            var bestScore = 0;

            foreach (var result in results)
            {
                var score = Math.Max(
                        ScoreTitle(normalizedName, titleSelector(result)),
                        ScoreTitle(normalizedName, originalTitleSelector(result)))
                    + ScoreYear(year, releaseDateSelector(result)?.Year);

                // Strictly greater, so ties keep the earlier, more relevant result.
                if (score > bestScore)
                {
                    bestScore = score;
                    best = result;
                }
            }

            return best;
        }

        private static int ScoreTitle(string normalizedName, string? title)
        {
            var normalizedTitle = NormalizeTitle(title);

            if (string.Equals(normalizedName, normalizedTitle, StringComparison.Ordinal))
            {
                return TitleExactScore;
            }

            // Whole words only, otherwise "Wall" half matches "Wall Street".
            return normalizedTitle.Length > normalizedName.Length
                && normalizedTitle[normalizedName.Length] == ' '
                && normalizedTitle.StartsWith(normalizedName, StringComparison.Ordinal)
                    ? TitlePrefixScore
                    : 0;
        }

        private static int ScoreYear(int year, int? resultYear)
        {
            if (year <= 0 || resultYear is not int candidateYear)
            {
                return 0;
            }

            // Regional and festival release dates routinely straddle a new year, so a year off by one is as good as an exact one.
            return Math.Abs(candidateYear - year) <= 1 ? YearScore : 0;
        }

        /// <summary>
        /// Maps the TMDb provided roles for crew members to Jellyfin roles.
        /// </summary>
        /// <param name="crew">Crew member to map against the Jellyfin person types.</param>
        /// <returns>The Jellyfin person type.</returns>
        public static PersonKind MapCrewToPersonType(Crew crew)
        {
            if (string.Equals(crew.Department, "directing", StringComparison.OrdinalIgnoreCase)
                && string.Equals(crew.Job, "director", StringComparison.OrdinalIgnoreCase))
            {
                return PersonKind.Director;
            }

            if (string.Equals(crew.Department, "production", StringComparison.OrdinalIgnoreCase)
                && string.Equals(crew.Job, "producer", StringComparison.OrdinalIgnoreCase))
            {
                return PersonKind.Producer;
            }

            if (string.Equals(crew.Department, "writing", StringComparison.OrdinalIgnoreCase)
                && crew.Job is not null && _writerJobs.Contains(crew.Job))
            {
                return PersonKind.Writer;
            }

            return PersonKind.Unknown;
        }

        /// <summary>
        /// Maps an aggregated TMDb cast list, whose entries hold every role their member played.
        /// </summary>
        /// <param name="cast">The aggregated cast list, or <c>null</c>.</param>
        /// <param name="config">The configuration deciding how much of the cast to keep.</param>
        /// <param name="getProfileUrl">Resolves a profile path into an absolute image url.</param>
        /// <returns>One credit per role played.</returns>
        internal static IEnumerable<PersonInfo> MapAggregateCast(
            IReadOnlyList<CastAggregate>? cast,
            PluginConfiguration config,
            Func<string?, string?> getProfileUrl)
        {
            if (cast is null)
            {
                yield break;
            }

            var billed = cast
                .Where(member => !string.IsNullOrWhiteSpace(member.Name))
                .Where(member => !config.HideMissingCastMembers || !string.IsNullOrEmpty(member.ProfilePath))
                .OrderBy(member => member.Order)
                .Take(config.MaxCastMembers);

            foreach (var member in billed)
            {
                // An actor playing several characters over the run gets one aggregated entry holding
                // every role, so each of them becomes a credit of its own here. Their own billing puts
                // the character they played the longest first.
                var characters = member.Roles?
                    .Where(role => !string.IsNullOrWhiteSpace(role.Character))
                    .OrderByDescending(role => role.EpisodeCount)
                    .Select(role => role.Character!.Trim())
                    .ToArray();

                if (characters is null || characters.Length == 0)
                {
                    characters = [string.Empty];
                }

                foreach (var character in characters)
                {
                    yield return CreateCredit(member.Name!, member.Id, member.ProfilePath, member.Order, character, getProfileUrl);
                }
            }
        }

        /// <summary>
        /// Maps a TMDb cast list whose entries hold the one character their member is credited for.
        /// </summary>
        /// <param name="cast">The cast list, or <c>null</c>.</param>
        /// <param name="config">The configuration deciding how much of the cast to keep.</param>
        /// <param name="getProfileUrl">Resolves a profile path into an absolute image url.</param>
        /// <returns>One credit per cast entry.</returns>
        internal static IEnumerable<PersonInfo> MapCast(
            IReadOnlyList<Cast>? cast,
            PluginConfiguration config,
            Func<string?, string?> getProfileUrl)
        {
            if (cast is null)
            {
                yield break;
            }

            var billed = cast
                .Where(member => !string.IsNullOrWhiteSpace(member.Name))
                .Where(member => !config.HideMissingCastMembers || !string.IsNullOrEmpty(member.ProfilePath))
                .OrderBy(member => member.Order)
                .Take(config.MaxCastMembers);

            foreach (var member in billed)
            {
                yield return CreateCredit(member.Name!, member.Id, member.ProfilePath, member.Order, member.Character?.Trim() ?? string.Empty, getProfileUrl);
            }
        }

        private static PersonInfo CreateCredit(string name, int id, string? profilePath, int? order, string role, Func<string?, string?> getProfileUrl)
        {
            var personInfo = new PersonInfo
            {
                Name = name.Trim(),
                Role = role,
                Type = PersonKind.Actor,
                SortOrder = order,
                ImageUrl = getProfileUrl(profilePath)
            };

            if (id > 0)
            {
                personInfo.SetProviderId(MetadataProvider.Tmdb, id.ToString(CultureInfo.InvariantCulture));
            }

            return personInfo;
        }

        /// <summary>
        /// Determines whether a video is a trailer.
        /// </summary>
        /// <param name="video">The TMDb video.</param>
        /// <returns>A boolean indicating whether the video is a trailer.</returns>
        public static bool IsTrailerType(Video video)
        {
            return string.Equals(video.Site, "youtube", StringComparison.OrdinalIgnoreCase)
                   && (string.Equals(video.Type, "trailer", StringComparison.OrdinalIgnoreCase)
                       || string.Equals(video.Type, "teaser", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Normalizes a language string for use with TMDb's include image language parameter.
        /// </summary>
        /// <param name="preferredLanguage">The preferred language as either a 2 letter code with or without country code.</param>
        /// <param name="countryCode">The country code, ISO 3166-1.</param>
        /// <returns>The comma separated language string.</returns>
        public static string GetImageLanguagesParam(string preferredLanguage, string? countryCode = null)
        {
            var languages = new List<string>();

            if (!string.IsNullOrEmpty(preferredLanguage))
            {
                preferredLanguage = NormalizeLanguage(preferredLanguage, countryCode);

                // TMDb matches no images for es-419, only for the bare language or a country variant
                if (preferredLanguage.EndsWith("-419", StringComparison.Ordinal))
                {
                    preferredLanguage = preferredLanguage[..^4];
                }

                languages.Add(preferredLanguage);
            }

            languages.Add("null");

            // Always add English as fallback language
            if (!string.Equals(preferredLanguage, "en", StringComparison.OrdinalIgnoreCase))
            {
                languages.Add("en");
            }

            return string.Join(',', languages);
        }

        /// <summary>
        /// Normalizes a language string for use with TMDb's language parameter.
        /// </summary>
        /// <param name="language">The language code.</param>
        /// <param name="countryCode">The country code.</param>
        /// <returns>The normalized language code.</returns>
        [return: NotNullIfNotNull(nameof(language))]
        public static string? NormalizeLanguage(string? language, string? countryCode = null)
        {
            if (string.IsNullOrEmpty(language))
            {
                return language;
            }

            // Handle es-419 (Latin American Spanish) by converting to regional variant
            if (string.Equals(language, "es-419", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(countryCode))
            {
                language = string.Equals(countryCode, "AR", StringComparison.OrdinalIgnoreCase)
                    ? "es-AR"
                    : "es-MX";
            }

            // TMDb requires this to be uppercase
            // Everything after the hyphen must be written in uppercase due to a way TMDb wrote their API.
            // See here: https://www.themoviedb.org/talk/5119221d760ee36c642af4ad?page=3#56e372a0c3a3685a9e0019ab
            var parts = language.Split('-');

            if (parts.Length == 2)
            {
                // TMDb doesn't support Switzerland (de-CH, it-CH or fr-CH) so use the language (de, it or fr) without country code
                if (string.Equals(parts[1], "CH", StringComparison.OrdinalIgnoreCase))
                {
                    return parts[0];
                }

                language = parts[0] + "-" + parts[1].ToUpperInvariant();
            }

            return language;
        }

        /// <summary>
        /// Determines the language code to report for an image.
        /// </summary>
        /// <remarks>
        /// TMDb keeps an image's region in iso_3166_1, which is what separates a pt-PT poster from a pt-BR
        /// one. The region is added to the returned code only when it differs from the requested one, as in
        /// a pt-PT image for a pt-BR request. TMDb files nearly every image under a region, so adding it
        /// unconditionally would return en-US for an image that has to keep matching a plain "en" request.
        /// </remarks>
        /// <param name="imageLanguage">The image's ISO 639-1 language code.</param>
        /// <param name="imageRegion">The image's ISO 3166-1 country code.</param>
        /// <param name="requestLanguage">The requested language code.</param>
        /// <returns>The language code.</returns>
        public static string GetImageLanguage(string? imageLanguage, string? imageRegion, string? requestLanguage)
        {
            // TMDb now returns xx for no language instead of an empty string.
            if (string.IsNullOrEmpty(imageLanguage) || string.Equals(imageLanguage, "xx", StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty;
            }

            if (string.IsNullOrEmpty(requestLanguage))
            {
                return imageLanguage;
            }

            var requestParts = requestLanguage.Split('-');

            if (requestParts.Length != 2 || !string.Equals(requestParts[0], imageLanguage, StringComparison.OrdinalIgnoreCase))
            {
                return imageLanguage;
            }

            return string.IsNullOrEmpty(imageRegion) || IsRequestedRegion(imageRegion, requestParts[1])
                ? requestLanguage
                : imageLanguage + "-" + imageRegion.ToUpperInvariant();
        }

        private static bool IsRequestedRegion(string imageRegion, string requestRegion)
        {
            // TMDb has no Latin American (419) region, it files those images under the individual countries.
            if (string.Equals(requestRegion, "419", StringComparison.Ordinal))
            {
                return !string.Equals(imageRegion, "ES", StringComparison.OrdinalIgnoreCase);
            }

            // TMDb has no Swiss variants either, NormalizeLanguage requests the bare language instead.
            return string.Equals(requestRegion, "CH", StringComparison.OrdinalIgnoreCase)
                || string.Equals(imageRegion, requestRegion, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Determines whether the configured image size fetches the image at its original resolution.
        /// An unset size falls back to <see cref="OriginalImageSize"/>, see TmdbClientManager.GetUrl.
        /// </summary>
        /// <param name="size">The configured image size.</param>
        /// <returns><c>true</c> if the original image is fetched; otherwise, <c>false</c>.</returns>
        public static bool IsOriginalImageSize(string? size)
            => string.IsNullOrEmpty(size) || string.Equals(size, OriginalImageSize, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Combines the metadata country code and the parental rating from the API into the value we store in our database.
        /// </summary>
        /// <param name="countryCode">The ISO 3166-1 country code of the rating country.</param>
        /// <param name="ratingValue">The rating value returned by the TMDb API.</param>
        /// <returns>The combined parental rating of country code+rating value.</returns>
        public static string BuildParentalRating(string countryCode, string ratingValue)
        {
            // Exclude US because we store US values as TV-14 without the country code.
            var ratingPrefix = string.Equals(countryCode, "US", StringComparison.OrdinalIgnoreCase) ? string.Empty : countryCode + "-";
            var newRating = ratingPrefix + ratingValue;

            return newRating.Replace("DE-", "FSK-", StringComparison.OrdinalIgnoreCase);
        }
    }
}
