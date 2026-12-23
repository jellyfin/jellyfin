using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.FileScan.Delta;

/// <summary>
/// Finds stored containers whose own metadata changed, such as a series with an edited <c>tvshow.nfo</c>. Nothing about the
/// media files in them tells that.
/// </summary>
/// <remarks>
/// The walk has just listed these folders, so everything is taken from the listings of the scan. What has changed since then is found by
/// the next scan. Only what is not in a listing is looked for on the file system, because it can still be there.
/// </remarks>
internal sealed class OutdatedFolders
{
    private static readonly string[] _extensions = [".nfo", ".xml", .. BaseItem.SupportedImageExtensions];

    private readonly IKnownFileIndex _knownFiles;
    private readonly IFileSystem _fileSystem;

    /// <summary>
    /// Initializes a new instance of the <see cref="OutdatedFolders"/> class.
    /// </summary>
    /// <param name="knownFiles">Knows the containers of the database.</param>
    /// <param name="fileSystem">The file system.</param>
    public OutdatedFolders(IKnownFileIndex knownFiles, IFileSystem fileSystem)
    {
        _knownFiles = knownFiles;
        _fileSystem = fileSystem;
    }

    /// <summary>
    /// Finds the containers.
    /// </summary>
    /// <param name="libraryId">The ID of the library.</param>
    /// <param name="contexts">The contexts of the roots that were scanned.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The IDs of the containers.</returns>
    public async Task<IReadOnlyList<Guid>> FindAsync(Guid libraryId, IReadOnlyList<ScanContext> contexts, CancellationToken cancellationToken)
    {
        if (contexts.Count == 0)
        {
            return [];
        }

        // All of them belong to the same scan.
        var directories = contexts[0].DirectoryService;
        var intervalDays = contexts[0].LibraryOptions.AutomaticRefreshIntervalDays;
        var isWholeLibrary = contexts.All(c => c.Root.StartPath is null);
        var folders = new Dictionary<Guid, KnownFolder>();
        foreach (var scope in isWholeLibrary ? [null] : contexts.Select(c => (FolderScope?)c.Root.Scope))
        {
            foreach (var folder in await _knownFiles.GetKnownFoldersAsync(libraryId, scope, cancellationToken).ConfigureAwait(false))
            {
                folders[folder.ItemId] = folder;
            }
        }

        var posters = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        var result = new List<Guid>();
        foreach (var folder in folders.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (folder.Path is null ? !isWholeLibrary : !contexts.Any(c => IsInScope(folder.Path, c.Root)))
            {
                continue;
            }

            if ((folder.Path is null || Exists(folder.Path, directories))
                && (FileDates.IsRefreshDue(folder.DateLastRefreshedUtc, intervalDays)
                    || folder.ImagePaths.Any(p => !ImageExists(p, folder.Path, directories))
                    || (folder.Path is not null && GetLastChange(folder.Path, posters, directories) > folder.DateLastSavedUtc)))
            {
                result.Add(folder.ItemId);
            }
        }

        return result;
    }

    // The images of a season can be in the folder of the series.
    private bool IsInScope(string path, LibraryScanRoot root)
        => root.StartPath is not { } start
            ? _fileSystem.ContainsSubPath(root.Path, path)
            : _fileSystem.AreEqual(start, path)
                || _fileSystem.AreEqual(start, Path.GetDirectoryName(path) ?? string.Empty)
                || (root.IsRecursive && _fileSystem.ContainsSubPath(start, path));

    // A folder that is not there is listed as an empty one.
    private bool Exists(string path, IDirectoryService directories) => List(path, directories).Count > 0 || _fileSystem.DirectoryExists(path);

    // Any other folder, such as the one for the metadata of an item, is not part of the library and was not listed.
    private bool ImageExists(string path, string? folder, IDirectoryService directories)
    {
        var imageFolder = Path.GetDirectoryName(path);
        var isListed = folder is not null
            && !string.IsNullOrEmpty(imageFolder)
            && (_fileSystem.AreEqual(imageFolder, folder) || _fileSystem.AreEqual(imageFolder, Path.GetDirectoryName(folder) ?? string.Empty))
            && List(imageFolder, directories).Any(f => !f.IsDirectory && string.Equals(f.FullName, path, StringComparison.Ordinal));
        return isListed || _fileSystem.FileExists(path);
    }

    private static DateTime GetLastChange(string path, Dictionary<string, DateTime> posters, IDirectoryService directories)
    {
        var parent = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(parent))
        {
            return GetLastChange(path, _ => true, directories);
        }

        if (!posters.TryGetValue(parent, out var lastPoster))
        {
            lastPoster = GetLastChange(parent, f => f.Name.StartsWith("season", StringComparison.OrdinalIgnoreCase), directories);
            posters[parent] = lastPoster;
        }

        var lastChange = GetLastChange(path, _ => true, directories);
        return lastChange > lastPoster ? lastChange : lastPoster;
    }

    private static DateTime GetLastChange(string path, Func<FileSystemMetadata, bool> isRelevant, IDirectoryService directories)
        => List(path, directories)
            .Where(f => !f.IsDirectory && _extensions.Contains(f.Extension, StringComparer.OrdinalIgnoreCase) && isRelevant(f))
            .Select(FileDates.GetLastChange)
            .DefaultIfEmpty()
            .Max();

    private static IReadOnlyList<FileSystemMetadata> List(string path, IDirectoryService directories)
    {
        try
        {
            return directories.GetFileSystemEntries(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The walk has reported it already.
            return [];
        }
    }
}
