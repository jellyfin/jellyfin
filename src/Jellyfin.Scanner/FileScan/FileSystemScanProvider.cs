using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Emby.Naming.Common;
using Jellyfin.Scanner.FileScan.Ignore;
using Jellyfin.Scanner.FileScan.Subtitles;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.FileScan;

/// <summary>
/// Walks a library root on the file system and yields its media files.
/// </summary>
/// <remarks>
/// Folders are read one at a time, when the consumer asks for more files, and all files of one folder are yielded
/// together. The walk lists them through <see cref="ScanContext.DirectoryService"/>, because the next stages need the same
/// folders. It keeps the listings in memory, but starts over once there are too many of them.
/// </remarks>
internal sealed class FileSystemScanProvider : IFileScanProvider
{
    private static readonly string[] _dvdFileExtensions = [".ifo", ".vob", ".bup"];
    private static readonly string[] _metadataExtensions = [".nfo", ".xml", ".opf"];
    private static readonly string[] _containerMetadataFiles = ["tvshow.nfo", "season.nfo", "artist.nfo", "album.nfo", "collection.xml"];

    private readonly IFileSystem _fileSystem;
    private readonly ScanIgnoreRuleSet _ignoreRules;
    private readonly ILogger<FileSystemScanProvider> _logger;

    private readonly HashSet<string> _mediaExtensions;
    private readonly HashSet<string> _photoExtensions;
    private readonly HashSet<string> _folderSidecarExtensions;
    private readonly HashSet<string> _fileSidecarExtensions;
    private readonly ExternalFileExtensions _externalExtensions;
    private readonly HashSet<string> _externalAudioExtensions;
    private readonly HashSet<string> _subtitleExtensions;

    /// <summary>
    /// Initializes a new instance of the <see cref="FileSystemScanProvider"/> class.
    /// </summary>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="namingOptions">The naming options, which define what counts as a media file.</param>
    /// <param name="imageProcessor">The image processor, which defines what counts as a photo.</param>
    /// <param name="ignoreRules">The ignore rules.</param>
    /// <param name="multiFileSubtitles">The subtitle formats made of several files, whose files are sidecars too.</param>
    /// <param name="externalExtensions">Knows which files can be streams of another one.</param>
    /// <param name="logger">The logger.</param>
    public FileSystemScanProvider(
        IFileSystem fileSystem,
        NamingOptions namingOptions,
        IImageProcessor imageProcessor,
        ScanIgnoreRuleSet ignoreRules,
        MultiFileSubtitles multiFileSubtitles,
        ExternalFileExtensions externalExtensions,
        ILogger<FileSystemScanProvider> logger)
    {
        _fileSystem = fileSystem;
        _ignoreRules = ignoreRules;
        _logger = logger;

        _mediaExtensions = CreateSet(
            namingOptions.VideoFileExtensions,
            namingOptions.StubFileExtensions,
            namingOptions.AudioFileExtensions,
            namingOptions.BookFileExtensions,
            Playlist.SupportedExtensions);
        _photoExtensions = CreateSet(imageProcessor.SupportedInputFormats.Select(f => "." + f));
        _externalExtensions = externalExtensions;
        _externalAudioExtensions = CreateSet(namingOptions.ExternalAudioFileExtensions);
        _subtitleExtensions = CreateSet(namingOptions.SubtitleFileExtensions, multiFileSubtitles.Extensions);
        _folderSidecarExtensions = CreateSet(_metadataExtensions, BaseItem.SupportedImageExtensions);
        _fileSidecarExtensions = CreateSet(_folderSidecarExtensions, _subtitleExtensions, namingOptions.LyricFileExtensions);
    }

    /// <inheritdoc />
    public string Name => "File system";

    /// <inheritdoc />
    public IAsyncEnumerable<ScannedFile> ScanAsync(LibraryScanRoot root, ScanContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(context);

        return Scan(root, context, cancellationToken).ToAsyncEnumerable();
    }

    private static HashSet<string> CreateSet(params IEnumerable<IEnumerable<string>> extensions)
        => extensions.SelectMany(e => e).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static bool HasExtension(FileSystemMetadata file, IEnumerable<string> extensions)
        => extensions.Contains(Path.GetExtension(file.FullName), StringComparer.OrdinalIgnoreCase);

    private static bool HasName(FileSystemMetadata entry, string name)
        => string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<FileSystemMetadata> FindContainerMetadata(IEnumerable<FileSystemMetadata> files)
        => files.Where(f => _containerMetadataFiles.Contains(f.Name, StringComparer.OrdinalIgnoreCase));

    private IEnumerable<ScannedFile> Scan(LibraryScanRoot root, ScanContext context, CancellationToken cancellationToken)
    {
        var pending = new Stack<(FileSystemMetadata Folder, IReadOnlyList<string> ContainerMetadata)>();
        if (GetStart(root, context) is { } start)
        {
            pending.Push(start);
        }

        // The box set folders above the current folder. The walk goes depth first, so each is left for good once the next
        // folder is not in it.
        var boxSets = new Stack<OpenBoxSet>();
        while (pending.TryPop(out var current))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var (folder, containerMetadata) = current;
            foreach (var file in LeaveBoxSets(boxSets, folder.FullName, root.LibraryId))
            {
                yield return file;
            }

            FolderContent content;
            var isRoot = _fileSystem.AreEqual(folder.FullName, context.Root.Path);
            try
            {
                content = ReadFolder(folder, isRoot, context);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One unreadable folder must neither stop the scan nor look like a folder without files.
                _logger.LogError(ex, "Unable to read {Path}, leaving its items as they are", folder.FullName);
                context.MarkIncomplete(folder.FullName);
                SetHasMedia(boxSets);
                continue;
            }

            if (content.ContainerMetadata.Count > 0)
            {
                containerMetadata = [.. content.ContainerMetadata, .. containerMetadata];
            }

            foreach (var subfolder in root.IsRecursive ? content.Subfolders : [])
            {
                pending.Push((subfolder, containerMetadata));
            }

            var hasMedia = false;
            foreach (var file in content.CreateScannedFiles(root.LibraryId, containerMetadata))
            {
                hasMedia = true;
                yield return file;
            }

            if (hasMedia)
            {
                SetHasMedia(boxSets);
            }

            if (!isRoot && BoxSetFolder.IsBoxSet(folder.Name, content.FileNames))
            {
                // Without the subfolders, the walk does not come across what is in them.
                hasMedia = hasMedia || (!root.IsRecursive && content.Subfolders.Exists(f => HoldsMedia(f, context)));
                boxSets.Push(new OpenBoxSet(folder, content, containerMetadata) { HasMedia = hasMedia });
            }
        }

        foreach (var file in LeaveBoxSets(boxSets, null, root.LibraryId))
        {
            yield return file;
        }
    }

    private bool HoldsMedia(FileSystemMetadata folder, ScanContext context)
    {
        try
        {
            var content = ReadFolder(folder, false, context);
            return !content.HasNoMedia || content.Subfolders.Exists(f => HoldsMedia(f, context));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // It can have some.
            _logger.LogWarning(ex, "Unable to read {Path}", folder.FullName);
            return true;
        }
    }

    private static void SetHasMedia(Stack<OpenBoxSet> boxSets)
    {
        foreach (var boxSet in boxSets)
        {
            boxSet.HasMedia = true;
        }
    }

    // A box set folder with media below it is a container of that media. Without any, it is an item of its own, which
    // lists items that are somewhere else.
    private IEnumerable<ScannedFile> LeaveBoxSets(Stack<OpenBoxSet> boxSets, string? nextPath, Guid libraryId)
    {
        while (boxSets.TryPeek(out var boxSet) && (nextPath is null || !_fileSystem.ContainsSubPath(boxSet.Folder.FullName, nextPath)))
        {
            boxSets.Pop();
            if (!boxSet.HasMedia)
            {
                boxSet.Content.AddMedia(boxSet.Folder);
                foreach (var file in boxSet.Content.CreateScannedFiles(libraryId, boxSet.ContainerMetadata))
                {
                    yield return file;
                }
            }
        }
    }

    // Nothing if the folder to start in is gone or excluded. Then there is nothing in it for the library.
    private (FileSystemMetadata Folder, IReadOnlyList<string> ContainerMetadata)? GetStart(LibraryScanRoot root, ScanContext context)
    {
        if (root.StartPath is null || _fileSystem.AreEqual(root.StartPath, root.Path))
        {
            return (_fileSystem.GetDirectoryInfo(root.Path), []);
        }

        if (!_fileSystem.DirectoryExists(root.StartPath))
        {
            return null;
        }

        var folders = new List<FileSystemMetadata>();
        for (var path = root.StartPath; !string.IsNullOrEmpty(path) && !_fileSystem.AreEqual(path, root.Path); path = Path.GetDirectoryName(path))
        {
            folders.Add(_fileSystem.GetDirectoryInfo(path));
        }

        if (!root.HasPlaylistFolders && folders.Exists(f => _ignoreRules.ShouldIgnore(f, context)))
        {
            return null;
        }

        // The walk itself adds those of the first folder.
        var containerMetadata = folders
            .Skip(1)
            .SelectMany(f => FindContainerMetadata(ListFolder(f.FullName, context).Where(e => !e.IsDirectory)))
            .Where(f => !_ignoreRules.ShouldIgnore(f, context))
            .Select(f => f.FullName)
            .ToList();
        return (folders[0], containerMetadata);
    }

    // The next stages need the same folders, so they are listed through the cache of the scan. A folder that is not there is empty to it,
    // and then everything in it would be deleted. So only the file system can tell that a folder is empty: it fails if there is none.
    private IReadOnlyList<FileSystemMetadata> ListFolder(string path, ScanContext context)
        => context.DirectoryService.GetFileSystemEntries(path) is { Length: > 0 } entries ? entries : _fileSystem.GetFileSystemEntries(path).ToList();

    private FolderContent ReadFolder(FileSystemMetadata folder, bool isRoot, ScanContext context)
    {
        if (context.Root.HasPlaylistFolders)
        {
            return ReadPlaylistFolder(folder, isRoot, context);
        }

        var files = new List<FileSystemMetadata>();
        var subfolders = new List<FileSystemMetadata>();
        foreach (var entry in ListFolder(folder.FullName, context))
        {
            if (!_ignoreRules.ShouldIgnore(entry, context))
            {
                (entry.IsDirectory ? subfolders : files).Add(entry);
            }
        }

        // What lies in the root itself belongs to the library, not to one of its items.
        var content = new FolderContent(subfolders, hasOwnSidecars: !isRoot) { FileNames = files.Select(f => f.Name).ToList() };
        if (!isRoot)
        {
            content.ContainerMetadata.AddRange(FindContainerMetadata(files).Select(f => f.FullName));
            ReadDisc(folder, files, content, context);
        }

        foreach (var file in files.Where(f => HasExtension(f, _mediaExtensions)))
        {
            content.AddMedia(file);
        }

        // The probe takes an audio file named after a video as a track of it, so the video changes with it.
        foreach (var file in files.Where(f => HasExtension(f, _externalAudioExtensions)))
        {
            content.AddMediaAsSidecar(file, m => _externalExtensions.CanBelongTo(file.FullName, m.FullName, m.IsDirectory));
        }

        foreach (var file in files.Where(f => !HasExtension(f, _mediaExtensions)))
        {
            // The probe looks for subtitles of videos only. An audio track with a longer name must not take them.
            Func<FileSystemMetadata, bool>? canOwn = HasExtension(file, _subtitleExtensions) ? m => _externalExtensions.CanBelongTo(file.FullName, m.FullName, m.IsDirectory) : null;
            if (HasExtension(file, _fileSidecarExtensions) && content.TryAddSidecar(file, canOwn))
            {
                continue;
            }

            if (context.Root.HasPhotos && HasExtension(file, _photoExtensions))
            {
                content.AddPhoto(file);
            }
            else if (HasExtension(file, _folderSidecarExtensions))
            {
                content.AddFolderSidecar(file);
            }
        }

        if (!isRoot && content.IsEmpty && PlaylistFolder.IsPlaylist(folder.Name, files))
        {
            content.AddMedia(folder);
        }

        return content;
    }

    // The users choose the names, so the ignore rules do not apply.
    private FolderContent ReadPlaylistFolder(FileSystemMetadata folder, bool isRoot, ScanContext context)
    {
        var entries = ListFolder(folder.FullName, context).ToList();
        if (isRoot)
        {
            return new FolderContent(entries.Where(e => e.IsDirectory).ToList(), hasOwnSidecars: false);
        }

        var content = new FolderContent([], hasOwnSidecars: true);
        if (_fileSystem.AreEqual(Path.GetDirectoryName(folder.FullName) ?? string.Empty, context.Root.Path))
        {
            content.AddMedia(folder);
            foreach (var file in entries.Where(e => !e.IsDirectory && HasExtension(e, _folderSidecarExtensions)))
            {
                content.AddFolderSidecar(file);
            }
        }

        return content;
    }

    // A DVD or BluRay structure is one media item, represented by the folder that contains it.
    private void ReadDisc(FileSystemMetadata folder, List<FileSystemMetadata> files, FolderContent content, ScanContext context)
    {
        var isDisc = false;
        foreach (var subfolder in content.Subfolders.ToArray())
        {
            var isDvd = HasName(subfolder, DiscFolder.DvdFolderName);
            if (!isDvd && !HasName(subfolder, DiscFolder.BluRayFolderName))
            {
                continue;
            }

            var discFiles = ListFolder(subfolder.FullName, context).Where(f => !f.IsDirectory).ToList();
            if (isDvd && !discFiles.Any(f => HasExtension(f, [DiscFolder.DvdVideoExtension])))
            {
                continue;
            }

            isDisc = true;
            content.Subfolders.Remove(subfolder);
            foreach (var file in discFiles.Where(f => HasExtension(f, _metadataExtensions)))
            {
                content.AddFolderSidecar(file);
            }
        }

        if (files.Any(f => HasName(f, DiscFolder.DvdIndexFileName)))
        {
            isDisc = true;
            files.RemoveAll(f => HasExtension(f, _dvdFileExtensions));
        }

        if (isDisc)
        {
            content.AddMedia(folder);
        }
    }

    private sealed record OpenBoxSet(FileSystemMetadata Folder, FolderContent Content, IReadOnlyList<string> ContainerMetadata)
    {
        public bool HasMedia { get; set; }
    }
}
