using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.FileScan;

/// <summary>
/// Recognises folders that represent a playlist. Such a folder holds no media, only a list of other items.
/// </summary>
internal static class PlaylistFolder
{
    /// <summary>
    /// The part of the folder name that marks a playlist.
    /// </summary>
    public const string NameMarker = "[playlist]";

    private const string ContentFileName = "playlist.xml";

    /// <summary>
    /// Checks whether a folder is marked as a playlist.
    /// </summary>
    /// <param name="folderName">The name of the folder.</param>
    /// <param name="files">The files in the folder.</param>
    /// <returns><c>true</c> if it is.</returns>
    public static bool IsPlaylist(string folderName, IEnumerable<FileSystemMetadata> files)
        => folderName.Contains(NameMarker, StringComparison.OrdinalIgnoreCase)
            || files.Any(f => string.Equals(f.Name, ContentFileName, StringComparison.OrdinalIgnoreCase));
}
