using System;
using System.IO;
using System.Linq;
using Jellyfin.Scanner.FileScan;
using Jellyfin.Scanner.FileScan.Ignore;
using MediaBrowser.Controller.Scanning;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Identification.Folders;

/// <summary>
/// Lists folders for the classifiers, which have to look at the neighbours of a file to tell what it is.
/// </summary>
internal sealed class FolderReader
{
    private readonly FolderCache<FolderListing> _cache = new();
    private readonly ScanIgnoreRuleSet _ignoreRules;
    private readonly ILogger<FolderReader> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="FolderReader"/> class.
    /// </summary>
    /// <param name="ignoreRules">The ignore rules.</param>
    /// <param name="logger">The logger.</param>
    public FolderReader(ScanIgnoreRuleSet ignoreRules, ILogger<FolderReader> logger)
    {
        _ignoreRules = ignoreRules;
        _logger = logger;
    }

    /// <summary>
    /// Checks whether a path is the library root itself.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <param name="context">The scan context.</param>
    /// <returns><c>true</c> if it is.</returns>
    public static bool IsRoot(string path, ScanContext context)
        => string.Equals(
            Path.TrimEndingDirectorySeparator(path),
            Path.TrimEndingDirectorySeparator(context.Root.Path),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>
    /// Lists a folder that the scanned file depends on.
    /// </summary>
    /// <param name="path">The path of the folder.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The content.</returns>
    /// <exception cref="IOException">The folder cannot be read.</exception>
    public FolderListing Read(string path, ScanContext context)
        => _cache.GetOrCreate(
            context,
            path,
            () =>
            {
                var entries = context.DirectoryService.GetFileSystemEntries(path).Where(e => !_ignoreRules.ShouldIgnore(e, context)).ToList();
                return new FolderListing(path, entries.Where(e => !e.IsDirectory).ToList(), entries.Where(e => e.IsDirectory).ToList());
            });

    /// <summary>
    /// Lists a folder next to the scanned file. If it cannot be read, it counts as empty, so that one broken folder does
    /// not keep its neighbours from being identified.
    /// </summary>
    /// <param name="path">The path of the folder.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The content.</returns>
    public FolderListing ReadNeighbour(string path, ScanContext context)
    {
        try
        {
            return Read(path, context);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Unable to read {Path}, identifying the files around it without it", path);
            return new FolderListing(path, [], []);
        }
    }

    /// <summary>
    /// Checks whether a folder is a DVD or BluRay structure, which is one media item.
    /// </summary>
    /// <param name="folder">The folder.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The kind of disc, or <c>null</c> if it is none.</returns>
    public DiscKind? GetDiscKind(FolderListing folder, ScanContext context)
    {
        foreach (var subfolder in folder.Subfolders)
        {
            if (string.Equals(subfolder.Name, DiscFolder.BluRayFolderName, StringComparison.OrdinalIgnoreCase))
            {
                return DiscKind.BluRay;
            }

            if (string.Equals(subfolder.Name, DiscFolder.DvdFolderName, StringComparison.OrdinalIgnoreCase)
                && ReadNeighbour(subfolder.FullName, context).Files.Any(f =>
                    string.Equals(Path.GetExtension(f.Name), DiscFolder.DvdVideoExtension, StringComparison.OrdinalIgnoreCase)))
            {
                return DiscKind.Dvd;
            }
        }

        return folder.HasFile(DiscFolder.DvdIndexFileName) ? DiscKind.Dvd : null;
    }
}
