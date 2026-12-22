using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Emby.Naming.Audio;
using Emby.Naming.Common;
using Emby.Naming.Video;
using Jellyfin.Data.Enums;
using Jellyfin.Extensions;
using Jellyfin.Scanner.FileScan.Subtitles;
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
    // File systems and the database store times with different precision.
    private static readonly TimeSpan _timeTolerance = TimeSpan.FromSeconds(1);

    private static readonly StringComparer _pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private readonly IKnownFileIndex _knownFiles;
    private readonly IFileSystem _fileSystem;
    private readonly NamingOptions _namingOptions;
    private readonly MultiFileSubtitles _multiFileSubtitles;
    private readonly string[] _videoExternalExtensions;
    private readonly ILogger<ChangeDetector> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ChangeDetector"/> class.
    /// </summary>
    /// <param name="knownFiles">The files the database knows.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="namingOptions">The naming options.</param>
    /// <param name="multiFileSubtitles">The subtitle formats made of several files.</param>
    /// <param name="logger">The logger.</param>
    public ChangeDetector(IKnownFileIndex knownFiles, IFileSystem fileSystem, NamingOptions namingOptions, MultiFileSubtitles multiFileSubtitles, ILogger<ChangeDetector> logger)
    {
        _knownFiles = knownFiles;
        _fileSystem = fileSystem;
        _namingOptions = namingOptions;
        _multiFileSubtitles = multiFileSubtitles;
        _videoExternalExtensions = [.. namingOptions.SubtitleFileExtensions, .. multiFileSubtitles.Extensions, .. namingOptions.ExternalAudioFileExtensions];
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
        var knownFiles = new Dictionary<string, KnownFile>(_pathComparer);
        await foreach (var knownFile in _knownFiles.GetKnownFilesAsync(context.Root.LibraryId, cancellationToken).ConfigureAwait(false))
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

            var isChanged = context.Request.Mode == ScanMode.Full || HasFileChanged(file, knownFile) || HaveExternalFilesChanged(file, knownFile, context);
            yield return file with
            {
                ChangeKind = isChanged ? FileChangeKind.Changed : FileChangeKind.Unchanged,
                NeedsRefresh = !isChanged && NeedsRefresh(file, knownFile, context),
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

    private static bool HasFileChanged(ScannedFile file, KnownFile knownFile)
    {
        // The file system reports neither size nor date of a disc folder. What the database has for it is the size of
        // the disc content and the date the item was added.
        return !file.IsDirectory
            && ((file.LastModifiedUtc - knownFile.DateModifiedUtc).Duration() > _timeTolerance
                || (knownFile.Size is { } size && size != file.Size));
    }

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
                || knownFile.ImagePaths.Any(p => !file.SidecarPaths.Contains(p, _pathComparer) && !_fileSystem.FileExists(p)));

    // Subtitles, audio tracks and lyrics are streams of the item, so adding or deleting one changes it. Edited NFO files and
    // images do not change the file: Stage 3 tracks those. What is found is compared with what the media probe would record of
    // it, which for a subtitle made of several files depends on which of them are there.
    private bool HaveExternalFilesChanged(ScannedFile file, KnownFile knownFile, ScanContext context)
    {
        var foundPaths = _multiFileSubtitles.GetRecordedPaths(file.SidecarPaths.Where(p => IsExternalFileOf(file, p, context)).ToList()).ToHashSet(_pathComparer);
        var knownPaths = knownFile.ExternalFilePaths.ToHashSet(_pathComparer);

        // A known path that was not found is not necessarily gone: downloaded subtitles can be in the metadata folder. Only a
        // part of a subtitle made of several files can be next to the item and still not be recorded, because another is missing.
        return !foundPaths.IsSubsetOf(knownPaths)
            || knownFile.ExternalFilePaths.Any(p => !foundPaths.Contains(p) && ((_multiFileSubtitles.IsPart(p) && IsNextTo(file, p)) || !_fileSystem.FileExists(p)));
    }

    private bool IsNextTo(ScannedFile file, string path)
        => Path.GetDirectoryName(path) is { } folder
            && (_fileSystem.AreEqual(folder, Path.GetDirectoryName(file.Path) ?? string.Empty) || (file.IsDirectory && _fileSystem.AreEqual(folder, file.Path)));

    // Accepts only what the media probe would also pick up for this file. Anything else would never be recorded, and
    // so look new in every scan.
    private bool IsExternalFileOf(ScannedFile file, string sidecarPath, ScanContext context)
    {
        IReadOnlyList<string> extensions;
        if (IsVideo(file, context))
        {
            extensions = _videoExternalExtensions;
        }
        else if (AudioFileParser.IsAudioFile(file.Path, _namingOptions))
        {
            extensions = _namingOptions.LyricFileExtensions;
        }
        else
        {
            return false;
        }

        var name = Path.GetFileNameWithoutExtension(file.Path.AsSpan());
        var sidecarName = Path.GetFileNameWithoutExtension(sidecarPath.AsSpan());
        return extensions.Contains(Path.GetExtension(sidecarPath.AsSpan()), StringComparison.OrdinalIgnoreCase)
            && sidecarName.StartsWith(name, StringComparison.OrdinalIgnoreCase)
            && (sidecarName.Length == name.Length || _namingOptions.MediaFlagDelimiters.Contains(sidecarName[name.Length]));
    }

    // Some extensions, such as .strm, are used for videos and songs. A library of music or books has no videos.
    private bool IsVideo(ScannedFile file, ScanContext context)
        => file.IsDirectory
            || (context.CollectionType is not (CollectionType.music or CollectionType.books) && VideoResolver.IsVideoFile(file.Path, _namingOptions));

    // A file that was not seen is only gone if its folder could be read. Anything else, such as a share that is
    // offline, must not delete items.
    private IReadOnlyList<KnownFile> GetRemovedFiles(IReadOnlyList<KnownFile> missingFiles, ScanContext context)
    {
        if (missingFiles.Count == 0)
        {
            return [];
        }

        // Checked after the walk, because the share can go offline while it runs.
        if (!IsRootAccessible(context))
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

    private bool IsRootAccessible(ScanContext context)
    {
        try
        {
            return context.DirectoryService.IsAccessible(context.Root.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
