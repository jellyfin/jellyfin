using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Api.Models.ScannerDtos;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;

namespace Jellyfin.Api.Helpers;

/// <summary>
/// Describes the progress of scans.
/// </summary>
public static class ScanProgressHelper
{
    /// <summary>
    /// Describes scans.
    /// </summary>
    /// <param name="scans">The scans.</param>
    /// <returns>The descriptions, in the same order.</returns>
    public static IReadOnlyList<ScanProgressDto> Describe(IEnumerable<ActiveScan> scans)
    {
        ArgumentNullException.ThrowIfNull(scans);

        return scans.Select(scan => new ScanProgressDto
        {
            Id = scan.Request.CorrelationId,
            State = GetState(scan),
            Mode = scan.Request.Mode,
            LibraryIds = scan.LibraryIds,
            ItemIds = scan.Request.ItemIds,
            Paths = scan.Request.RootPaths,
            StartTime = scan.StartedUtc,
            Stage = scan.Progress?.Stage,
            Progress = scan.Progress?.Percent ?? 0,
            DetectedCount = scan.Progress?.FilesFound ?? 0,
            IdentifiedCount = scan.Progress?.Identified ?? 0,
            EnrichedCount = scan.Progress?.Enriched ?? 0,
            PersistedCount = scan.Progress?.Persisted ?? 0,
            DispatchedCount = scan.Progress?.QueuedForPostProcessing ?? 0
        }).ToList();
    }

    /// <summary>
    /// Gets the state of several scans together.
    /// </summary>
    /// <param name="scans">The scans.</param>
    /// <returns>The highest state of them.</returns>
    public static ScanState GetState(IReadOnlyList<ScanProgressDto> scans)
        => scans.Select(s => s.State).DefaultIfEmpty(ScanState.Idle).Max();

    /// <summary>
    /// Finds the scans that include an item.
    /// </summary>
    /// <param name="scans">The scans.</param>
    /// <param name="item">The item.</param>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <returns>The scans of the item itself, of something it is in, and of its libraries.</returns>
    public static IReadOnlyList<ActiveScan> FindForItem(IReadOnlyList<ActiveScan> scans, BaseItem item, ILibraryManager libraryManager, IFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(scans);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(libraryManager);
        ArgumentNullException.ThrowIfNull(fileSystem);

        if (scans.Count == 0)
        {
            return [];
        }

        // A library is refreshed by refreshing its folders. Something without a path, such as a season, is in one that has it.
        BaseItem[] itemAndParents = [item, .. item.GetParents()];
        var ids = itemAndParents.Select(i => i.Id).Concat(item is CollectionFolder library ? library.PhysicalFolderIds : []).ToHashSet();
        var paths = itemAndParents.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).ToList();
        var libraryIds = item is CollectionFolder ? [item.Id] : libraryManager.GetCollectionFolders(item).Select(f => f.Id).ToHashSet();

        return scans.Where(IsIncluded).ToList();

        bool IsIncluded(ActiveScan scan) => scan.Request.Mode switch
        {
            ScanMode.MetadataOnly or ScanMode.ImagesOnly => scan.Request.ItemIds.Any(ids.Contains),
            ScanMode.Path => scan.Request.RootPaths.Any(root => paths.Exists(path => fileSystem.AreEqual(root, path) || fileSystem.ContainsSubPath(root, path))),
            _ => scan.LibraryIds.Any(libraryIds.Contains)
        };
    }

    private static ScanState GetState(ActiveScan scan) => scan switch
    {
        { StartedUtc: null } => ScanState.Waiting,
        { IsStopping: true } => ScanState.Stopping,
        _ => ScanState.Running
    };
}
