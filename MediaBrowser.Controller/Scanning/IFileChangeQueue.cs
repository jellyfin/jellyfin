namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// Receives changes that were noticed in the file system and has the affected folders scanned once they settle.
/// </summary>
/// <remarks>
/// Unlike the legacy library monitor, nothing is lost while a scan runs: the changes are scanned after it.
/// </remarks>
public interface IFileChangeQueue
{
    /// <summary>
    /// Reports a file or folder that was added, changed or deleted.
    /// </summary>
    /// <param name="path">The path.</param>
    void Add(string path);
}
