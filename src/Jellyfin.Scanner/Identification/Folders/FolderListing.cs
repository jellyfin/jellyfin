using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.Identification.Folders;

/// <summary>
/// The content of a folder without what the ignore rules exclude.
/// </summary>
/// <param name="Path">The path of the folder.</param>
/// <param name="Files">The files.</param>
/// <param name="Subfolders">The subfolders.</param>
internal sealed record FolderListing(
    string Path,
    IReadOnlyList<FileSystemMetadata> Files,
    IReadOnlyList<FileSystemMetadata> Subfolders)
{
    /// <summary>
    /// Gets the name of the folder.
    /// </summary>
    public string Name => System.IO.Path.GetFileName(Path);

    /// <summary>
    /// Checks whether there is a file with the given name, ignoring case.
    /// </summary>
    /// <param name="name">The file name.</param>
    /// <returns><c>true</c> if there is.</returns>
    public bool HasFile(string name) => Files.Any(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
}
