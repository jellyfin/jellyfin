#pragma warning disable CS1591

using System;
using System.Text.Json.Serialization;

namespace MediaBrowser.Controller.Entities
{
    /// <summary>
    /// Class UserItemData.
    /// </summary>
    public class UserItemData
    {
        public const double MinLikeValue = 6.5;

        /// <summary>
        /// The _rating.
        /// </summary>
        private double? _rating;

        /// <summary>
        /// Gets or sets the key.
        /// </summary>
        /// <value>The key.</value>
        public required string Key { get; set; }

        /// <summary>
        /// Gets or sets the users 0-10 rating.
        /// </summary>
        /// <value>The rating.</value>
        /// <exception cref="ArgumentOutOfRangeException">Rating;A 0 to 10 rating is required for UserItemData.</exception>
        public double? Rating
        {
            get
            {
                return _rating;
            }

            set
            {
                if (value.HasValue)
                {
                    if (value.Value < 0 || value.Value > 10)
                    {
                        throw new ArgumentOutOfRangeException(nameof(value), "A 0 to 10 rating is required for UserItemData.");
                    }
                }

                _rating = value;
            }
        }

        /// <summary>
        /// Gets or sets the playback position ticks.
        /// </summary>
        /// <value>The playback position ticks.</value>
        public long PlaybackPositionTicks { get; set; }

        /// <summary>
        /// Gets or sets the play count.
        /// </summary>
        /// <value>The play count.</value>
        public int PlayCount { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether this instance is favorite.
        /// </summary>
        /// <value><c>true</c> if this instance is favorite; otherwise, <c>false</c>.</value>
        public bool IsFavorite { get; set; }

        /// <summary>
        /// Gets or sets the last played date.
        /// </summary>
        /// <value>The last played date.</value>
        public DateTime? LastPlayedDate { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether this <see cref="UserItemData" /> is played.
        /// </summary>
        /// <value><c>true</c> if played; otherwise, <c>false</c>.</value>
        public bool Played { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether this has been partially played.
        /// </summary>
        /// <value><c>true</c> if played; otherwise, <c>false</c>.</value>
        public bool PartiallyPlayed { get; set; }

        /// <summary>
        /// Gets or sets the skip count.
        /// </summary>
        /// <value>The skip count.</value>
        public int SkipCount { get; set; }

        /// <summary>
        /// Gets or sets the last skipped date.
        /// </summary>
        /// <value>The last skipped date.</value>
        public DateTime? LastSkippedDate { get; set; }

        /// <summary>
        /// Gets or sets the index of the audio stream.
        /// </summary>
        /// <value>The index of the audio stream.</value>
        public int? AudioStreamIndex { get; set; }

        /// <summary>
        /// Gets or sets the index of the subtitle stream.
        /// </summary>
        /// <value>The index of the subtitle stream.</value>
        public int? SubtitleStreamIndex { get; set; }

        /// <summary>
        /// Gets or sets the generic progress state for complex media types.
        /// </summary>
        /// <remarks>
        /// This field stores position information that cannot be represented as simple ticks,
        /// such as EPUB CFI (Canonical Fragment Identifier) strings for precise ebook locations.
        /// This field is null for standard video/audio content where <see cref="PlaybackPositionTicks"/> is sufficient.
        /// </remarks>
        /// <value>The progress state string, or null if not applicable.</value>
        public string? ProgressState { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the item is liked or not.
        /// This should never be serialized.
        /// </summary>
        /// <value><c>null</c> if [likes] contains no value, <c>true</c> if [likes]; otherwise, <c>false</c>.</value>
        [JsonIgnore]
        public bool? Likes
        {
            get
            {
                if (Rating is not null)
                {
                    return Rating >= MinLikeValue;
                }

                return null;
            }

            set
            {
                if (value.HasValue)
                {
                    Rating = value.Value ? 10 : 1;
                }
                else
                {
                    Rating = null;
                }
            }
        }
    }
}
