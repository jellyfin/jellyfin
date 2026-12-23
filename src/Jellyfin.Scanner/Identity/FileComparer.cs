using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.Identity;

/// <summary>
/// Compares files by date and size.
/// </summary>
internal sealed class FileComparer : IFileComparer
{
    // The folder that the server itself has for collections. It is not on a drive that can be missing, and is empty without any.
    private const string CollectionsFolderName = "collections";

    // File systems and the database store times with different precision. A key cannot have a tolerance: of three dates, the
    // first two and the last two can be close enough, but not the first and the last.
    private static readonly TimeSpan _dateTolerance = TimeSpan.FromSeconds(1);

    private readonly IFileSystem _fileSystem;

    /// <summary>
    /// Initializes a new instance of the <see cref="FileComparer"/> class.
    /// </summary>
    /// <param name="fileSystem">The file system.</param>
    public FileComparer(IFileSystem fileSystem)
    {
        _fileSystem = fileSystem;
    }

    /// <inheritdoc />
    public bool HasChanged(DateTime storedDate, long? storedSize, DateTime foundDate, long? foundSize)
        => (foundDate - storedDate).Duration() > _dateTolerance
            || (storedSize is { } before && foundSize is { } after && before != after);

    /// <inheritdoc />
    public bool IsFolderGone(string? path, IEnumerable<string> rootPaths, IDirectoryService directoryService)
    {
        ArgumentNullException.ThrowIfNull(rootPaths);
        ArgumentNullException.ThrowIfNull(directoryService);

        if (string.IsNullOrEmpty(path))
        {
            return true;
        }

        if (directoryService.GetDirectory(path) is not null)
        {
            return false;
        }

        var rootPath = rootPaths.FirstOrDefault(p => _fileSystem.ContainsSubPath(p, path));
        return rootPath is null || IsRootAccessible(rootPath, directoryService);
    }

    /// <inheritdoc />
    public bool IsRootAccessible(string path, IDirectoryService directoryService)
    {
        ArgumentNullException.ThrowIfNull(directoryService);

        try
        {
            return directoryService.IsAccessible(path)
                || (string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(path)), CollectionsFolderName, StringComparison.OrdinalIgnoreCase)
                    && _fileSystem.DirectoryExists(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
