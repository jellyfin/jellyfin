using System;
using System.IO;
using Emby.Naming.Common;

namespace Emby.Naming.TV
{
    /// <summary>
    /// Used to parse information about series from paths containing more information that only the series name.
    /// Uses the same regular expressions as the EpisodePathParser but have different success criteria.
    /// </summary>
    public static class SeriesPathParser
    {
        /// <summary>
        /// Parses information about series from path.
        /// </summary>
        /// <param name="options"><see cref="NamingOptions"/> object containing EpisodeExpressions and MultipleEpisodeExpressions.</param>
        /// <param name="path">Path.</param>
        /// <returns>Returns <see cref="SeriesPathParserResult"/> object.</returns>
        public static SeriesPathParserResult Parse(NamingOptions options, string path)
        {
            SeriesPathParserResult? result = null;

            foreach (var expression in options.EpisodeExpressions)
            {
                // Optimistic expressions (bare numbers, "01.blah", etc.) are only meant for
                // episode parsing and produce false series names on release folder names like
                // "Silo.S03.1080p.WEB-DL..." (e.g. reading "264" as S02E64). Skip them here.
                if (expression.IsOptimistic)
                {
                    continue;
                }

                var currentResult = Parse(path, expression);
                if (currentResult.Success)
                {
                    result = currentResult;
                    break;
                }
            }

            if (result is not null)
            {
                if (!string.IsNullOrEmpty(result.SeriesName))
                {
                    result.SeriesName = result.SeriesName.Trim(' ', '_', '.', '-', ',');
                    if (IsSeasonName(result.SeriesName))
                    {
                        var seriesName = GetSeriesNameFromSeasonFolder(path);
                        if (!string.IsNullOrEmpty(seriesName))
                        {
                            return new SeriesPathParserResult
                            {
                                SeriesName = seriesName.Trim(' ', '_', '.', '-', ','),
                                Success = true
                            };
                        }

                        return new SeriesPathParserResult();
                    }
                }
            }

            return result ?? new SeriesPathParserResult();
        }

        internal static string? GetSeriesNameFromSeasonFolder(string path)
        {
            var seasonPath = Path.GetDirectoryName(path);
            var seriesPath = seasonPath is null ? null : Path.GetDirectoryName(seasonPath);
            if (string.IsNullOrEmpty(seasonPath)
                || string.IsNullOrEmpty(seriesPath)
                || !SeasonPathParser.Parse(seasonPath, seriesPath, true, true).Success)
            {
                return null;
            }

            return Path.GetFileName(seriesPath);
        }

        private static bool IsSeasonName(string name)
        {
            return string.Equals(name, "Season", StringComparison.OrdinalIgnoreCase)
                || SeasonPathParser.Parse(name, null, true, true).Success;
        }

        private static SeriesPathParserResult Parse(string name, EpisodeExpression expression)
        {
            var result = new SeriesPathParserResult();

            var match = expression.Regex.Match(name);

            if (match.Success && match.Groups.Count >= 3)
            {
                if (expression.IsNamed)
                {
                    // Reject implausible season numbers (e.g. resolutions like 1280x720
                    // read as S1280E720), mirroring EpisodePathParser.
                    var seasonNumberGroup = match.Groups["seasonnumber"];
                    if (seasonNumberGroup.Success
                        && int.TryParse(seasonNumberGroup.ValueSpan, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var seasonNumber)
                        && ((seasonNumber >= 200 && seasonNumber < 1928) || seasonNumber > 2500))
                    {
                        return result;
                    }

                    result.SeriesName = match.Groups["seriesname"].Value;
                    result.Success = !string.IsNullOrEmpty(result.SeriesName) && !seasonNumberGroup.ValueSpan.IsEmpty;
                }
            }

            return result;
        }
    }
}
