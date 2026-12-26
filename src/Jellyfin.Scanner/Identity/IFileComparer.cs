using System;
using System.Collections.Generic;
using MediaBrowser.Controller.Providers;

namespace Jellyfin.Scanner.Identity;

/// <summary>
/// The only place of the scanner that compares the state of files and folders with what is stored about them.
/// </summary>
internal interface IFileComparer
{
    /// <summary>
    /// Checks whether a file is another one than the stored one, or was changed.
    /// </summary>
    /// <param name="storedDate">The stored modification date.</param>
    /// <param name="storedSize">The stored size, or <c>null</c> if it is not known.</param>
    /// <param name="foundDate">The modification date of the file.</param>
    /// <param name="foundSize">The size of the file, or <c>null</c> if it is not known. That of a folder never is.</param>
    /// <returns><c>true</c> if it did change. A size that is not known says nothing.</returns>
    bool HasChanged(DateTime storedDate, long? storedSize, DateTime foundDate, long? foundSize);

    /// <summary>
    /// Checks whether a folder is gone. One on a drive that is not connected is not.
    /// </summary>
    /// <param name="path">The path of the folder. Without one it counts as gone.</param>
    /// <param name="rootPaths">The folders of the library.</param>
    /// <param name="directoryService">Reads the folders.</param>
    /// <returns><c>true</c> if it is gone.</returns>
    bool IsFolderGone(string? path, IEnumerable<string> rootPaths, IDirectoryService directoryService);

    /// <summary>
    /// Checks whether a folder of a library can be read and has something in it. A drive that is not connected often leaves an
    /// empty folder behind.
    /// </summary>
    /// <param name="path">The path of the folder.</param>
    /// <param name="directoryService">Reads the folder.</param>
    /// <returns><c>true</c> if it can be read.</returns>
    bool IsRootAccessible(string path, IDirectoryService directoryService);
}
