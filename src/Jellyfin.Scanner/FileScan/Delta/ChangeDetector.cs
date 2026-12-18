using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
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
    // File systems and the database store times with different precision. The legacy scanner allows the same difference.
    private static readonly TimeSpan _timeTolerance = TimeSpan.FromSeconds(1);

    private readonly IKnownFileIndex _knownFiles;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger<ChangeDetector> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ChangeDetector"/> class.
    /// </summary>
    /// <param name="knownFiles">The files the database knows.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="logger">The logger.</param>
    public ChangeDetector(IKnownFileIndex knownFiles, IFileSystem fileSystem, ILogger<ChangeDetector> logger)
    {
        _knownFiles = knownFiles;
        _fileSystem = fileSystem;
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
        var knownFiles = new Dictionary<string, KnownFile>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        await foreach (var knownFile in _knownFiles.GetKnownFilesAsync(context.Root.LibraryId, cancellationToken).ConfigureAwait(false))
        {
            if (_fileSystem.ContainsSubPath(context.Root.Path, knownFile.Path))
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

            var isChanged = context.Request.Mode == ScanMode.Full || HasChanged(file, knownFile);
            yield return file with
            {
                ChangeKind = isChanged ? FileChangeKind.Changed : FileChangeKind.Unchanged,
                KnownItemId = knownFile.ItemId
            };
        }

        foreach (var missing in GetRemovedFiles(knownFiles.Values.Where(f => !seen.Contains(f.ItemId)).ToList(), context))
        {
            yield return new ScannedFile
            {
                Path = missing.Path,
                LibraryId = context.Root.LibraryId,
                IsDirectory = missing.IsDirectory,
                LastModifiedUtc = missing.DateModifiedUtc,
                ChangeKind = FileChangeKind.Removed,
                KnownItemId = missing.ItemId
            };
        }
    }

    private static bool HasChanged(ScannedFile file, KnownFile knownFile)
    {
        // The recorded size of a disc folder is the size of its content, which Stage 1 does not know.
        return (file.LastModifiedUtc - knownFile.DateModifiedUtc).Duration() > _timeTolerance
            || (!file.IsDirectory && knownFile.Size is { } size && size != file.Size);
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
