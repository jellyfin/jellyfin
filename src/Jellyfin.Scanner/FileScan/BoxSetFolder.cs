using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.FileScan;

/// <summary>
/// Recognises folders that represent a box set. Such a folder can hold the movies of the box set, or only a list of items
/// that are anywhere in the libraries.
/// </summary>
internal static class BoxSetFolder
{
    /// <summary>
    /// The part of the folder name that marks a box set.
    /// </summary>
    public const string NameMarker = "[boxset]";

    /// <summary>
    /// The name of the file that describes a box set and lists its items.
    /// </summary>
    public const string MetadataFileName = "collection.xml";

    /// <summary>
    /// Checks whether a folder is marked as a box set.
    /// </summary>
    /// <param name="folderName">The name of the folder.</param>
    /// <param name="fileNames">The names of the files in the folder.</param>
    /// <returns><c>true</c> if it is.</returns>
    public static bool IsBoxSet(string folderName, IEnumerable<string> fileNames)
        => folderName.Contains(NameMarker, StringComparison.OrdinalIgnoreCase)
            || fileNames.Any(f => string.Equals(f, MetadataFileName, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Checks whether a folder is marked as a box set.
    /// </summary>
    /// <param name="folderName">The name of the folder.</param>
    /// <param name="files">The files in the folder.</param>
    /// <returns><c>true</c> if it is.</returns>
    public static bool IsBoxSet(string folderName, IEnumerable<FileSystemMetadata> files)
        => IsBoxSet(folderName, files.Select(f => f.Name));

    /// <summary>
    /// Gets the name of the box set.
    /// </summary>
    /// <param name="folderName">The name of the folder.</param>
    /// <returns>The name without the marker.</returns>
    public static string GetName(string folderName)
        => folderName.Replace(NameMarker, string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
}
