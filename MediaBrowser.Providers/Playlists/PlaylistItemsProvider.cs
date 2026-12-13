#nullable disable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;
using PlaylistsNET.Content;
using UtfUnknown;

namespace MediaBrowser.Providers.Playlists;

/// <summary>
/// Local playlist provider.
/// </summary>
public class PlaylistItemsProvider : ILocalMetadataProvider<Playlist>,
    IHasOrder,
    IForcedProvider,
    IHasItemChangeMonitor
{
    /// <summary>
    /// Minimum confidence required before a detected encoding is preferred over UTF-8.
    /// </summary>
    private const float MinimumEncodingConfidence = 0.5f;

    private readonly IFileSystem _fileSystem;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<PlaylistItemsProvider> _logger;
    private readonly CollectionType[] _ignoredCollections = [CollectionType.livetv, CollectionType.boxsets, CollectionType.playlists];

    /// <summary>
    /// Initializes a new instance of the <see cref="PlaylistItemsProvider"/> class.
    /// </summary>
    /// <param name="logger">Instance of the <see cref="ILogger{PlaylistItemsProvider}"/> interface.</param>
    /// <param name="libraryManager">Instance of the <see cref="ILibraryManager"/> interface.</param>
    /// <param name="fileSystem">Instance of the <see cref="IFileSystem"/> interface.</param>
    public PlaylistItemsProvider(ILogger<PlaylistItemsProvider> logger, ILibraryManager libraryManager, IFileSystem fileSystem)
    {
        _logger = logger;
        _libraryManager = libraryManager;
        _fileSystem = fileSystem;
    }

    /// <inheritdoc />
    public string Name => "Playlist Item Provider";

    /// <inheritdoc />
    public int Order => 100;

    /// <inheritdoc />
    public Task<MetadataResult<Playlist>> GetMetadata(
        ItemInfo info,
        IDirectoryService directoryService,
        CancellationToken cancellationToken)
    {
        var result = new MetadataResult<Playlist>()
        {
            Item = new Playlist
            {
                Path = info.Path
            }
        };
        Fetch(result);

        return Task.FromResult(result);
    }

    private void Fetch(MetadataResult<Playlist> result)
    {
        var item = result.Item;
        var path = item.Path;
        if (!Playlist.IsPlaylistFile(path))
        {
            return;
        }

        var extension = Path.GetExtension(path);
        if (!Playlist.SupportedExtensions.Contains(extension ?? string.Empty, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var (items, entryCount) = GetItems(path, extension);

        // A playlist file that parses to zero entries is authoritative: report it as
        // metadata with no children so a refresh clears the previously stored items
        // instead of retaining the last track. Entries that exist but do not resolve
        // (for example files that have not been indexed yet) must not clear anything.
        if (items.Length > 0 || entryCount == 0)
        {
            result.HasMetadata = true;
            item.LinkedChildren = items;
        }

        return;
    }

    private (LinkedChild[] Items, int EntryCount) GetItems(string path, string extension)
    {
        var libraryRoots = _libraryManager.GetUserRootFolder().Children
                            .OfType<CollectionFolder>()
                            .Where(f => f.CollectionType.HasValue && !_ignoredCollections.Contains(f.CollectionType.Value))
                            .SelectMany(f => f.PhysicalLocations)
                            .Distinct()
                            .ToList();

        using (var stream = File.OpenRead(path))
        {
            if (string.Equals(".wpl", extension, StringComparison.OrdinalIgnoreCase))
            {
                return GetWplItems(stream, path, libraryRoots);
            }

            if (string.Equals(".zpl", extension, StringComparison.OrdinalIgnoreCase))
            {
                return GetZplItems(stream, path, libraryRoots);
            }

            if (string.Equals(".m3u", extension, StringComparison.OrdinalIgnoreCase))
            {
                return GetM3uItemsWithEntryCount(stream, path, libraryRoots);
            }

            if (string.Equals(".m3u8", extension, StringComparison.OrdinalIgnoreCase))
            {
                return GetM3uItemsWithEntryCount(stream, path, libraryRoots);
            }

            if (string.Equals(".pls", extension, StringComparison.OrdinalIgnoreCase))
            {
                return GetPlsItems(stream, path, libraryRoots);
            }
        }

        return (Array.Empty<LinkedChild>(), 0);
    }

    private (LinkedChild[] Items, int EntryCount) GetPlsItems(Stream stream, string playlistPath, List<string> libraryRoots)
    {
        var content = new PlsContent();
        var playlist = content.GetFromStream(stream, DetectEncoding(stream, playlistPath));

        return ResolveEntries(playlist.PlaylistEntries.Select(i => i.Path), playlistPath, libraryRoots);
    }

    internal IEnumerable<LinkedChild> GetM3uItems(Stream stream, string playlistPath, List<string> libraryRoots)
        => GetM3uItemsWithEntryCount(stream, playlistPath, libraryRoots).Items;

    private (LinkedChild[] Items, int EntryCount) GetM3uItemsWithEntryCount(Stream stream, string playlistPath, List<string> libraryRoots)
    {
        var content = new M3uContent();
        var playlist = content.GetFromStream(stream, DetectEncoding(stream, playlistPath));

        return ResolveEntries(playlist.PlaylistEntries.Select(i => i.Path), playlistPath, libraryRoots);
    }

    private (LinkedChild[] Items, int EntryCount) ResolveEntries(IEnumerable<string> entryPaths, string playlistPath, List<string> libraryRoots)
    {
        var paths = entryPaths.ToList();
        var items = paths
                .Select(i => GetLinkedChild(i, playlistPath, libraryRoots))
                .Where(i => i is not null)
                .ToArray();
        return (items, paths.Count);
    }

    private Encoding DetectEncoding(Stream stream, string playlistPath)
    {
        var detected = CharsetDetector.DetectFromStream(stream).Detected;
        stream.Seek(0, SeekOrigin.Begin);

        if (detected?.Encoding is null || detected.Confidence < MinimumEncodingConfidence)
        {
            _logger.LogDebug("Could not detect the encoding of playlist {Path}, assuming UTF-8", playlistPath);
            return Encoding.UTF8;
        }

        _logger.LogDebug("Detected encoding {Encoding} for playlist {Path}", detected.Encoding.WebName, playlistPath);
        return detected.Encoding;
    }

    private (LinkedChild[] Items, int EntryCount) GetZplItems(Stream stream, string playlistPath, List<string> libraryRoots)
    {
        var content = new ZplContent();
        var playlist = content.GetFromStream(stream);

        return ResolveEntries(playlist.PlaylistEntries.Select(i => i.Path), playlistPath, libraryRoots);
    }

    private (LinkedChild[] Items, int EntryCount) GetWplItems(Stream stream, string playlistPath, List<string> libraryRoots)
    {
        var content = new WplContent();
        var playlist = content.GetFromStream(stream);

        return ResolveEntries(playlist.PlaylistEntries.Select(i => i.Path), playlistPath, libraryRoots);
    }

    private LinkedChild GetLinkedChild(string itemPath, string playlistPath, List<string> libraryRoots)
    {
        if (TryResolvePlaylistItem(itemPath, playlistPath, libraryRoots, out var item))
        {
            return new LinkedChild
            {
                ItemId = item.Id,
                Type = LinkedChildType.Manual
            };
        }

        return null;
    }

    private bool TryResolvePlaylistItem(string itemPath, string playlistPath, List<string> libraryPaths, out BaseItem item)
    {
        item = null;
        string pathToCheck = _fileSystem.MakeAbsolutePath(Path.GetDirectoryName(playlistPath), itemPath);
        if (!File.Exists(pathToCheck) && !TryNormalizePath(ref pathToCheck))
        {
            return false;
        }

        foreach (var libraryPath in libraryPaths)
        {
            if (pathToCheck.StartsWith(libraryPath, StringComparison.OrdinalIgnoreCase))
            {
                item = _libraryManager.FindByPath(pathToCheck, null);
                return item is not null;
            }
        }

        return false;
    }

    private static bool TryNormalizePath(ref string path)
    {
        foreach (var form in new[] { NormalizationForm.FormC, NormalizationForm.FormD })
        {
            string normalized;
            try
            {
                if (path.IsNormalized(form))
                {
                    continue;
                }

                normalized = path.Normalize(form);
            }
            catch (ArgumentException)
            {
                // The path is not valid Unicode, there is nothing to normalize.
                return false;
            }

            if (File.Exists(normalized))
            {
                path = normalized;
                return true;
            }
        }

        return false;
    }

    /// <inheritdoc />
    public bool HasChanged(BaseItem item, IDirectoryService directoryService)
    {
        var path = item.Path;
        if (!string.IsNullOrWhiteSpace(path) && item.IsFileProtocol)
        {
            var file = directoryService.GetFile(path);
            if (file is not null && item.HasChanged(file.LastWriteTimeUtc))
            {
                _logger.LogDebug("Refreshing {Path} due to date modified timestamp change.", path);
                return true;
            }
        }

        return false;
    }
}
