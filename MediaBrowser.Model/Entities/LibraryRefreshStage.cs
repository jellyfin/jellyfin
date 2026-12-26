namespace MediaBrowser.Model.Entities;

/// <summary>
/// The stages of the scan that refreshes a library.
/// </summary>
public enum LibraryRefreshStage
{
    /// <summary>
    /// An unknown stage.
    /// </summary>
    Unknown = 0,

    /// <summary>
    /// Looking for files.
    /// </summary>
    FileScan = 1,

    /// <summary>
    /// Finding out what the files are.
    /// </summary>
    Identification = 2,

    /// <summary>
    /// Putting the items into containers, such as seasons and albums.
    /// </summary>
    Aggregation = 3,

    /// <summary>
    /// Getting the metadata of the items.
    /// </summary>
    Enrichment = 4,

    /// <summary>
    /// Storing the items.
    /// </summary>
    Persistence = 5
}
