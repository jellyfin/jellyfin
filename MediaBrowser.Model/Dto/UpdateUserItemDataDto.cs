using System;

namespace MediaBrowser.Model.Dto
{
    /// <summary>
    /// This is used by the api to get information about a item user data.
    /// </summary>
    public class UpdateUserItemDataDto
    {
        /// <summary>
        /// Gets or sets the rating.
        /// </summary>
        /// <value>The rating.</value>
        public double? Rating { get; set; }

        /// <summary>
        /// Gets or sets the played percentage.
        /// </summary>
        /// <value>The played percentage.</value>
        public double? PlayedPercentage { get; set; }

        /// <summary>
        /// Gets or sets the unplayed item count.
        /// </summary>
        /// <value>The unplayed item count.</value>
        public int? UnplayedItemCount { get; set; }

        /// <summary>
        /// Gets or sets the playback position ticks.
        /// </summary>
        /// <value>The playback position ticks.</value>
        public long? PlaybackPositionTicks { get; set; }

        /// <summary>
        /// Gets or sets the play count.
        /// </summary>
        /// <value>The play count.</value>
        public int? PlayCount { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether this instance is favorite.
        /// </summary>
        /// <value><c>true</c> if this instance is favorite; otherwise, <c>false</c>.</value>
        public bool? IsFavorite { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether this <see cref="UpdateUserItemDataDto" /> is likes.
        /// </summary>
        /// <value><c>null</c> if [likes] contains no value, <c>true</c> if [likes]; otherwise, <c>false</c>.</value>
        public bool? Likes { get; set; }

        /// <summary>
        /// Gets or sets the last played date.
        /// </summary>
        /// <value>The last played date.</value>
        public DateTime? LastPlayedDate { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether this <see cref="UserItemDataDto" /> is played.
        /// </summary>
        /// <value><c>true</c> if played; otherwise, <c>false</c>.</value>
        public bool? Played { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether this has been partially played.
        /// </summary>
        /// <value><c>true</c> if played; otherwise, <c>false</c>.</value>
        public bool? PartiallyPlayed { get; set; }

        /// <summary>
        /// Gets or sets the skip count.
        /// </summary>
        /// <value>The skip count.</value>
        public int? SkipCount { get; set; }

        /// <summary>
        /// Gets or sets the last skipped date.
        /// </summary>
        /// <value>The last skipped date.</value>
        public DateTime? LastSkippedDate { get; set; }

        /// <summary>
        /// Gets or sets the key.
        /// </summary>
        /// <value>The key.</value>
        public string? Key { get; set; }

        /// <summary>
        /// Gets or sets the item identifier.
        /// </summary>
        /// <value>The item identifier.</value>
        public string? ItemId { get; set; }

        /// <summary>
        /// Gets or sets the generic progress state for complex media types.
        /// </summary>
        /// <remarks>
        /// This field stores position information that cannot be represented as simple ticks,
        /// such as EPUB CFI (Canonical Fragment Identifier) strings for precise ebook locations.
        /// </remarks>
        /// <value>The progress state string, or null if not applicable.</value>
        public string? ProgressState { get; set; }
    }
}
