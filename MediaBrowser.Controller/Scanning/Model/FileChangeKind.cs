namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// How a <see cref="ScannedFile"/> differs from what the database knows.
/// </summary>
public enum FileChangeKind
{
    /// <summary>
    /// The database has no item for this path.
    /// </summary>
    New = 0,

    /// <summary>
    /// The database has an item for this path, but the file was modified, or an external subtitle or lyrics file was
    /// added or deleted.
    /// </summary>
    Changed = 1,

    /// <summary>
    /// The database has an item for this path, and the file did not change. Its NFO and image files may have changed;
    /// Stage 3 tracks those.
    /// </summary>
    Unchanged = 2,

    /// <summary>
    /// The database has an item for this path but the file was not seen during the scan.
    /// </summary>
    Removed = 3
}
