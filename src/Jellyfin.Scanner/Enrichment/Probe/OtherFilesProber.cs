using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Identity;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Providers.MediaInfo;
using Microsoft.Extensions.Logging;
using VideoItem = MediaBrowser.Controller.Entities.Video;

namespace Jellyfin.Scanner.Enrichment.Probe;

/// <summary>
/// Probes the other versions and additional parts of a video together with it. They are items of their own, but until
/// Stage 4 only their paths are known.
/// </summary>
internal sealed class OtherFilesProber
{
    private readonly ProviderInvoker _providers;
    private readonly StoredItemLoader _storedItems;
    private readonly IItemIdGenerator _ids;
    private readonly IFileComparer _files;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger<OtherFilesProber> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="OtherFilesProber"/> class.
    /// </summary>
    /// <param name="providers">Knows the probe provider.</param>
    /// <param name="storedItems">Loads the stored versions and parts.</param>
    /// <param name="ids">Creates the IDs of new items.</param>
    /// <param name="files">Compares files with what is stored about them.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="logger">The logger.</param>
    public OtherFilesProber(
        ProviderInvoker providers,
        StoredItemLoader storedItems,
        IItemIdGenerator ids,
        IFileComparer files,
        IFileSystem fileSystem,
        ILogger<OtherFilesProber> logger)
    {
        _providers = providers;
        _storedItems = storedItems;
        _ids = ids;
        _files = files;
        _fileSystem = fileSystem;
        _logger = logger;
    }

    /// <summary>
    /// Gets how a version or a part is stored on disk.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <param name="primary">The video it belongs to.</param>
    /// <returns>The type.</returns>
    public static VideoType GetVideoType(string path, VideoItem primary)
        => primary.VideoType is VideoType.Dvd or VideoType.BluRay ? primary.VideoType
            : Path.GetExtension(path).ToUpperInvariant() is ".ISO" or ".IMG" ? VideoType.Iso
            : VideoType.VideoFile;

    /// <summary>
    /// Probes the files that are new or changed, or all of them if everything is refreshed.
    /// </summary>
    /// <typeparam name="TItem">The type of the item.</typeparam>
    /// <param name="item">The item that the files belong to.</param>
    /// <param name="run">The state of the enrichment.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The files that were probed. One that cannot be read does not affect the others.</returns>
    public async Task<IReadOnlyList<ProbedFile>> ProbeAsync<TItem>(TItem item, EnrichmentRun run, CancellationToken cancellationToken)
        where TItem : BaseItem
    {
        if (!run.Options.AllowMediaProbe
            || item is not VideoItem { IsPlaceHolder: false } video
            || video.LocalAlternateVersions.Length + video.AdditionalParts.Length == 0
            || _providers.GetProviders(item, run.Options).OfType<ProbeProvider>().FirstOrDefault() is not { } provider)
        {
            return [];
        }

        var paths = video.LocalAlternateVersions.Select(p => (Path: p, Type: video.GetType()))
            .Concat(video.AdditionalParts.Select(p => (Path: p, Type: typeof(VideoItem))))
            .DistinctBy(f => f.Path)
            .ToList();
        var stored = _storedItems.GetOtherFiles(run.Source, paths.Select(f => f.Path));
        var result = new List<ProbedFile>();
        foreach (var (path, type) in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await ProbeAsync(path, type, video, stored.GetValueOrDefault(path), provider, run, cancellationToken).ConfigureAwait(false) is { } file)
            {
                result.Add(file);
            }
        }

        return result;
    }

    private async Task<ProbedFile?> ProbeAsync(string path, Type type, VideoItem primary, VideoItem? stored, ProbeProvider provider, EnrichmentRun run, CancellationToken cancellationToken)
    {
        var file = Create(path, type, primary, stored);
        try
        {
            var info = _fileSystem.GetFileSystemInfo(path);
            if (!info.Exists || !NeedsProbe(stored, info, provider, run))
            {
                return null;
            }

            var probe = new MediaProbe();
            await provider.ProbeAsync(file, run.RefreshOptions, probe, cancellationToken).ConfigureAwait(false);
            return probe.WasProbed
                ? new ProbedFile { Item = file, MediaStreams = probe.MediaStreams, Chapters = probe.Chapters, Attachments = probe.Attachments }
                : null;
        }
#pragma warning disable CA1031 // A broken version must not keep the others out of the library.
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            _logger.LogError(ex, "Error probing {Path}", path);
            return new ProbedFile { Item = file, HasFailed = true };
        }
    }

    private bool NeedsProbe(VideoItem? stored, FileSystemMetadata info, ProbeProvider provider, EnrichmentRun run)
        => stored is null
            || run.IsForced
            || run.Context.Request.Mode == ScanMode.Full

            // The provider only looks at the date, and a copy can keep that of another file.
            || (!info.IsDirectory && _files.HasChanged(stored.DateModified, stored.Size, info.LastWriteTimeUtc, info.Length))
            || provider.HasChanged(stored, run.Context.DirectoryService);

    private VideoItem Create(string path, Type type, VideoItem primary, VideoItem? stored)
    {
        var file = (VideoItem)Activator.CreateInstance(type)!;

        // Stage 4 decides on the real one.
        file.Id = stored?.Id ?? _ids.Create(path, type, _ => false);
        file.Path = path;
        file.Name = primary.Name;
        file.ParentId = primary.ParentId;
        file.IsInMixedFolder = primary.IsInMixedFolder;
        file.VideoType = GetVideoType(path, primary);
        file.IsShortcut = string.Equals(Path.GetExtension(path), ".strm", StringComparison.OrdinalIgnoreCase);

        // The tags in the file are not used, because the metadata is that of the primary video.
        file.IsLocked = true;
        return file;
    }
}
