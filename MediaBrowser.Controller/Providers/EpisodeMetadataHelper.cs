using System;
using System.Collections.Generic;
using System.Text;

namespace MediaBrowser.Controller.Providers
{
    /// <summary>
    /// Helper methods for merging multi-episode metadata values.
    /// </summary>
    public static class EpisodeMetadataHelper
    {
        private const string Separator = " / ";

        /// <summary>
        /// Merges text values from multiple episodes with <c>" / "</c> without duplicating
        /// parts that are already present.
        /// </summary>
        /// <param name="values">The ordered sequence of episode values to merge.</param>
        /// <returns>The merged string, or <c>null</c> if all values are null or whitespace.</returns>
        public static string? MergeValues(IEnumerable<string?> values)
        {
            ArgumentNullException.ThrowIfNull(values);

            StringBuilder? merged = null;
            HashSet<string>? seenSegments = null;

            foreach (var value in values)
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    continue;
                }

                var trimmedValue = value.Trim();

                if (merged is null)
                {
                    merged = new StringBuilder(trimmedValue);
                    seenSegments = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    AddSegments(trimmedValue, seenSegments);
                    continue;
                }

                var segments = trimmedValue.Split(Separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                List<string>? newSegments = null;
                foreach (var segment in segments)
                {
                    if (!seenSegments!.Contains(segment))
                    {
                        (newSegments ??= new List<string>()).Add(segment);
                    }
                }

                if (newSegments is not null)
                {
                    foreach (var segment in newSegments)
                    {
                        merged.Append(Separator).Append(segment);
                    }

                    foreach (var segment in newSegments)
                    {
                        seenSegments!.Add(segment);
                    }
                }
            }

            return merged?.ToString();
        }

        private static void AddSegments(string value, HashSet<string> seenSegments)
        {
            foreach (var segment in value.Split(Separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                seenSegments.Add(segment);
            }
        }
    }
}
