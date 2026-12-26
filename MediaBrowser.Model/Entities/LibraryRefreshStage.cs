namespace MediaBrowser.Model.Entities;

/// <summary>
/// The stages of the scan that refreshes a library.
/// </summary>
public enum LibraryRefreshStage
{
    /// <summary>
    /// Looking for files.
    /// </summary>
    FileScan = 0,

    /// <summary>
    /// Finding out what the files are.
    /// </summary>
    Identification = 1,

    /// <summary>
    /// Putting the items into containers, such as seasons and albums.
    /// </summary>
    Aggregation = 2,

    /// <summary>
    /// Getting the metadata of the items.
    /// </summary>
    Enrichment = 3,

    /// <summary>
    /// Storing the items.
    /// </summary>
    Persistence = 4
}
