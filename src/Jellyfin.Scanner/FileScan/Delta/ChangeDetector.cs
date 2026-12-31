using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Emby.Naming.Common;
using Jellyfin.Scanner.FileScan.Subtitles;
using Jellyfin.Scanner.Identity;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.FileScan.Delta;

/// <summary>
/// Compares the files found under a library root with the files the database knows.
/// </summary>
/// <remarks>
/// A renamed file is reported as removed and new; recognising it as a move is up to the persistence planner.
/// </remarks>
internal sealed class ChangeDetector
{
    private readonly IKnownFileIndex _knownFiles;
    private readonly IFileSystem _fileSystem;
    private readonly IFileComparer _files;
    private readonly NamingOptions _namingOptions;
    private readonly MultiFileSubtitles _multiFileSubtitles;
    private readonly ExternalFileExtensions _externalExtensions;
    private readonly ILogger<ChangeDetector> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ChangeDetector"/> class.
    /// </summary>
    /// <param name="knownFiles">The files the database knows.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="files">Compares files.</param>
    /// <param name="namingOptions">The naming options.</param>
    /// <param name="multiFileSubtitles">The subtitle formats made of several files.</param>
    /// <param name="externalExtensions">Knows which files can be streams of another one.</param>
    /// <param name="logger">The logger.</param>
    public ChangeDetector(IKnownFileIndex knownFiles, IFileSystem fileSystem, IFileComparer files, NamingOptions namingOptions, MultiFileSubtitles multiFileSubtitles, ExternalFileExtensions externalExtensions, ILogger<ChangeDetector> logger)
    {
        _knownFiles = knownFiles;
        _fileSystem = fileSystem;
        _files = files;
        _namingOptions = namingOptions;
        _multiFileSubtitles = multiFileSubtitles;
        _externalExtensions = externalExtensions;
        _logger = logger;
    }

    /// <summary>
    /// Passes the found files through with their <see cref="ScannedFile.ChangeKind"/> set, followed by the removed files.
    /// </summary>
    /// <param name="files">All files found under the root of <paramref name="context"/>, from all providers.</param>
    /// <param name="context">The scan context.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The files.</returns>
    public async IAsyncEnumerable<ScannedFile> DetectAsync(
        IAsyncEnumerable<ScannedFile> files,
        ScanContext context,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // A library can have several roots, each scanned on its own. Only files below this one can be missing here.
        var knownFiles = new Dictionary<string, KnownFile>(IdentityKey.PathComparer);
        await foreach (var knownFile in _knownFiles.GetKnownFilesAsync(context.Root.LibraryId, context.Root.Scope, cancellationToken).ConfigureAwait(false))
        {
            if (IsInScope(knownFile.Path, context.Root))
            {
                knownFiles[knownFile.Path] = knownFile;
            }
        }

        var seen = new HashSet<Guid>();
        await foreach (var file in files.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            if (!knownFiles.TryGetValue(file.Path, out var knownFile))
            {
                yield return file with { ChangeKind = FileChangeKind.New };
                continue;
            }

            seen.Add(knownFile.ItemId);

            var isChanged = context.Request.Mode == ScanMode.ScanAll || HasFileChanged(file, knownFile);
            yield return file with
            {
                ChangeKind = isChanged ? FileChangeKind.Changed : FileChangeKind.Unchanged,
                NeedsRefresh = !isChanged && (HaveExternalFilesChanged(file, knownFile) || NeedsRefresh(file, knownFile, context)),
                KnownItemId = knownFile.ItemId
            };
        }

        foreach (var missing in GetRemovedFiles(knownFiles.Values.Where(f => !seen.Contains(f.ItemId)).ToList(), context))
        {
            yield return new ScannedFile
            {
                Path = missing.Path,
                LibraryId = context.Root.LibraryId,
                LastModifiedUtc = missing.DateModifiedUtc,
                Size = missing.Size ?? 0,
                ChangeKind = FileChangeKind.Removed,
                KnownItemId = missing.ItemId
            };
        }
    }

    // The file system reports neither size nor date of a disc folder. What the database has for it is the size of the disc
    // content and the date the item was added.
    private bool HasFileChanged(ScannedFile file, KnownFile knownFile)
        => !file.IsDirectory && _files.HasChanged(knownFile.DateModifiedUtc, knownFile.Size, file.LastModifiedUtc, file.Size);

    private bool IsInScope(string path, LibraryScanRoot root)
    {
        if (root.StartPath is not { } start)
        {
            return _fileSystem.ContainsSubPath(root.Path, path);
        }

        return _fileSystem.AreEqual(start, path)
            || (root.IsRecursive ? _fileSystem.ContainsSubPath(start, path) : _fileSystem.AreEqual(start, Path.GetDirectoryName(path) ?? string.Empty));
    }

    // Only answers whether a look is worth it. Stage 3 finds out what changed.
    private bool NeedsRefresh(ScannedFile file, KnownFile knownFile, ScanContext context)
        => !knownFile.IsPartOfOtherItem
            && (FileDates.IsRefreshDue(knownFile.DateLastRefreshedUtc, context.LibraryOptions.AutomaticRefreshIntervalDays)
                || file.SidecarsLastModifiedUtc > knownFile.DateLastSavedUtc
                || knownFile.ImagePaths.Any(p => !IsFound(p, file) && !_fileSystem.FileExists(p)));

    // The image can be the file itself.
    private static bool IsFound(string path, ScannedFile file)
        => IdentityKey.PathComparer.Equals(path, file.Path) || file.SidecarPaths.Contains(path, IdentityKey.PathComparer);

    // Subtitles, audio tracks and lyrics are streams of the item, but not part of the file. A renamed one keeps its dates, so only the
    // paths tell that it is new. For a subtitle made of several files, it depends on which of them are there what is recorded.
    private bool HaveExternalFilesChanged(ScannedFile file, KnownFile knownFile)
    {
        var foundPaths = _multiFileSubtitles.GetRecordedPaths(file.SidecarPaths.Where(p => IsExternalFileOf(file, p)).ToList()).ToHashSet(IdentityKey.PathComparer);
        var knownPaths = knownFile.ExternalFilePaths.ToHashSet(IdentityKey.PathComparer);

        // A known path that was not found is not necessarily gone: downloaded subtitles can be in the metadata folder. Only a
        // part of a subtitle made of several files can be next to the item and still not be recorded, because another is missing.
        return !foundPaths.IsSubsetOf(knownPaths)
            || knownFile.ExternalFilePaths.Any(p => !foundPaths.Contains(p) && ((_multiFileSubtitles.IsPart(p) && IsNextTo(file, p)) || !_fileSystem.FileExists(p)));
    }

    private bool IsNextTo(ScannedFile file, string path)
        => Path.GetDirectoryName(path) is { } folder
            && (_fileSystem.AreEqual(folder, Path.GetDirectoryName(file.Path) ?? string.Empty) || (file.IsDirectory && _fileSystem.AreEqual(folder, file.Path)));

    // Anything else would never be recorded, and so look new in every scan.
    private bool IsExternalFileOf(ScannedFile file, string sidecarPath)
    {
        if (!_externalExtensions.CanBelongTo(sidecarPath, file.Path, file.IsDirectory))
        {
            return false;
        }

        var name = Path.GetFileNameWithoutExtension(file.Path.AsSpan());
        var sidecarName = Path.GetFileNameWithoutExtension(sidecarPath.AsSpan());
        return sidecarName.StartsWith(name, StringComparison.OrdinalIgnoreCase)
            && (sidecarName.Length == name.Length || _namingOptions.MediaFlagDelimiters.Contains(sidecarName[name.Length]));
    }

    // A file that was not seen is only gone if its folder could be read. Anything else, such as a share that is
    // offline, must not delete items.
    private IReadOnlyList<KnownFile> GetRemovedFiles(IReadOnlyList<KnownFile> missingFiles, ScanContext context)
    {
        if (missingFiles.Count == 0)
        {
            return [];
        }

        // Checked after the walk, because the share can go offline while it runs.
        if (!_files.IsRootAccessible(context.Root.Path, context.DirectoryService))
        {
            _logger.LogWarning(
                "Library folder {Path} is inaccessible or empty, keeping {Count} items that were not found",
                context.Root.Path,
                missingFiles.Count);
            return [];
        }

        var incompletePaths = context.IncompletePaths;
        return missingFiles
            .Where(f => !incompletePaths.Any(p => _fileSystem.AreEqual(p, f.Path) || _fileSystem.ContainsSubPath(p, f.Path)))

            // Without the subfolders, a disc in one of them is not seen.
            .Where(f => context.Root.IsRecursive || !_fileSystem.DirectoryExists(f.Path) || _fileSystem.AreEqual(f.Path, context.Root.StartPath!))
            .ToList();
    }
}
