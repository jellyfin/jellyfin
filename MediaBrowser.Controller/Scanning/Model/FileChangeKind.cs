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
    /// The database has an item for this path but its size or modification time differs.
    /// </summary>
    Changed = 1,

    /// <summary>
    /// The database has an item for this path with the same size and modification time.
    /// </summary>
    Unchanged = 2,

    /// <summary>
    /// The database has an item for this path but the file was not seen during the scan.
    /// </summary>
    Removed = 3
}
