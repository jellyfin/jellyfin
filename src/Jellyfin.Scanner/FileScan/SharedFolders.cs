using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.FileScan;

/// <summary>
/// Tells what belongs to which library if libraries share folders.
/// </summary>
internal static class SharedFolders
{
    /// <summary>
    /// Checks whether a folder of a library is a part of another one. If <c>\\server\movies</c> is there, <c>\\server\movies\action</c> is
    /// scanned and stored with it, and not a second time for its own library.
    /// </summary>
    /// <param name="path">The path of the folder.</param>
    /// <param name="folders">The paths of the folders of all libraries.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <returns><c>true</c> if one of the others is around it.</returns>
    public static bool IsInOther(string path, IEnumerable<string> folders, IFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);

        // With a separator at its end, a folder would be inside itself.
        return folders.Any(f => !fileSystem.AreEqual(f, path) && fileSystem.ContainsSubPath(f, path));
    }

    /// <summary>
    /// Adds the libraries that have the folders of others, and so also what is in these.
    /// </summary>
    /// <param name="ids">The IDs of some libraries.</param>
    /// <param name="folders">The paths of the folders of all libraries, with the ID of the library.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <returns>The IDs of the libraries, and of those that have one of their folders or one around it.</returns>
    public static HashSet<Guid> AddThoseWithTheFolders(IReadOnlyCollection<Guid> ids, IReadOnlyCollection<(Guid LibraryId, string Path)> folders, IFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(fileSystem);

        var paths = folders.Where(f => ids.Contains(f.LibraryId)).Select(f => f.Path).ToList();
        return [.. ids, .. folders.Where(f => paths.Exists(p => fileSystem.AreEqual(f.Path, p) || fileSystem.ContainsSubPath(f.Path, p))).Select(f => f.LibraryId)];
    }
}
