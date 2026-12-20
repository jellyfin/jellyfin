namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// What a file was identified as by Stage 2.
/// </summary>
/// <remarks>
/// This is deliberately coarser than <c>BaseItemKind</c>: containers (series, seasons, albums, artists) are
/// described by <see cref="ContainerKind"/> instead, because Stage 2 only ever looks at leaf files.
/// </remarks>
public enum MediaKind
{
    /// <summary>
    /// Not identified.
    /// </summary>
    Unknown = 0,

    /// <summary>
    /// A movie.
    /// </summary>
    Movie = 1,

    /// <summary>
    /// A video that is neither a movie nor an episode (home videos, mixed libraries).
    /// </summary>
    Video = 2,

    /// <summary>
    /// A TV episode.
    /// </summary>
    Episode = 3,

    /// <summary>
    /// A music video.
    /// </summary>
    MusicVideo = 4,

    /// <summary>
    /// A trailer, theme video or other extra owned by another item. See <see cref="ParsedMediaInfo.ExtraType"/>.
    /// </summary>
    Extra = 5,

    /// <summary>
    /// A music track.
    /// </summary>
    Audio = 6,

    /// <summary>
    /// An audiobook file or chapter file.
    /// </summary>
    AudioBook = 7,

    /// <summary>
    /// An e-book or comic.
    /// </summary>
    Book = 8,

    /// <summary>
    /// A photo.
    /// </summary>
    Photo = 9,

    /// <summary>
    /// A playlist file.
    /// </summary>
    Playlist = 10,

    /// <summary>
    /// A folder that represents a box set and holds no media, only a list of items.
    /// </summary>
    BoxSet = 11
}
