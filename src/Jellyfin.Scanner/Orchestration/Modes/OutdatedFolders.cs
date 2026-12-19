using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.FileScan;
using Jellyfin.Scanner.Orchestration.Pipeline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.Orchestration.Modes;

/// <summary>
/// Finds stored containers whose own metadata changed, such as a series with an edited <c>tvshow.nfo</c>. Nothing about the
/// media files in them tells that.
/// </summary>
internal sealed class OutdatedFolders
{
    private static readonly string[] _extensions = [".nfo", ".xml", .. BaseItem.SupportedImageExtensions];

    private readonly IItemRepository _itemRepository;
    private readonly IFileSystem _fileSystem;

    /// <summary>
    /// Initializes a new instance of the <see cref="OutdatedFolders"/> class.
    /// </summary>
    /// <param name="itemRepository">The item repository.</param>
    /// <param name="fileSystem">The file system.</param>
    public OutdatedFolders(IItemRepository itemRepository, IFileSystem fileSystem)
    {
        _itemRepository = itemRepository;
        _fileSystem = fileSystem;
    }

    /// <summary>
    /// Finds the containers.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="contexts">The contexts of the roots that were scanned.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The IDs of the containers.</returns>
    public async Task<IReadOnlyList<Guid>> FindAsync(ScanLibrary library, IReadOnlyList<ScanContext> contexts, CancellationToken cancellationToken)
    {
        if (contexts.Count == 0)
        {
            return [];
        }

        var intervalDays = contexts[0].LibraryOptions.AutomaticRefreshIntervalDays;
        var isWholeLibrary = contexts.All(c => c.Root.StartPath is null);
        var folders = await _itemRepository.GetKnownFoldersAsync(library.Id, cancellationToken).ConfigureAwait(false);
        var posters = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        var result = new List<Guid>();
        foreach (var folder in folders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (folder.Path is null ? !isWholeLibrary : !contexts.Any(c => IsInScope(folder.Path, c.Root)))
            {
                continue;
            }

            if ((folder.Path is null || _fileSystem.DirectoryExists(folder.Path))
                && (FileDates.IsRefreshDue(folder.DateLastRefreshedUtc, intervalDays)
                    || folder.ImagePaths.Any(p => !_fileSystem.FileExists(p))
                    || (folder.Path is not null && GetLastChange(folder.Path, posters) > folder.DateLastSavedUtc)))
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

    private DateTime GetLastChange(string path, Dictionary<string, DateTime> posters)
    {
        var parent = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(parent))
        {
            return GetLastChange(path, _ => true);
        }

        if (!posters.TryGetValue(parent, out var lastPoster))
        {
            lastPoster = GetLastChange(parent, f => f.Name.StartsWith("season", StringComparison.OrdinalIgnoreCase));
            posters[parent] = lastPoster;
        }

        var lastChange = GetLastChange(path, _ => true);
        return lastChange > lastPoster ? lastChange : lastPoster;
    }

    private DateTime GetLastChange(string path, Func<FileSystemMetadata, bool> isRelevant)
    {
        try
        {
            return _fileSystem.GetFiles(path)
                .Where(f => _extensions.Contains(f.Extension, StringComparer.OrdinalIgnoreCase) && isRelevant(f))
                .Select(FileDates.GetLastChange)
                .DefaultIfEmpty()
                .Max();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Stage 1 has reported it already.
            return default;
        }
    }
}
