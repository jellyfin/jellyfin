namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// The part of a library that something is limited to.
/// </summary>
/// <param name="Path">The absolute path of a folder, or of a single file.</param>
/// <param name="IncludesSubfolders">Whether what is in the subfolders is included as well.</param>
public sealed record FolderScope(string Path, bool IncludesSubfolders = true);
