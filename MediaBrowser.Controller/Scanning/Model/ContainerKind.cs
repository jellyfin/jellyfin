namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// The kind of container a <see cref="ContainerKey"/> refers to.
/// </summary>
public enum ContainerKind
{
    /// <summary>
    /// A TV series.
    /// </summary>
    Series = 0,

    /// <summary>
    /// A season of a series.
    /// </summary>
    Season = 1,

    /// <summary>
    /// A music artist.
    /// </summary>
    MusicArtist = 2,

    /// <summary>
    /// A music album.
    /// </summary>
    MusicAlbum = 3,

    /// <summary>
    /// A box set (collection) defined by a folder.
    /// </summary>
    BoxSet = 4,

    /// <summary>
    /// A photo album.
    /// </summary>
    PhotoAlbum = 5,

    /// <summary>
    /// An audiobook made of several files.
    /// </summary>
    AudioBook = 6,

    /// <summary>
    /// A plain folder with no further meaning.
    /// </summary>
    Folder = 7,

    /// <summary>
    /// The item that owns an extra. The key is the owner's path.
    /// </summary>
    ExtrasOwner = 8
}
