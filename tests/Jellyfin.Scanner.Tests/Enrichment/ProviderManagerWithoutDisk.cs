using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller;
using MediaBrowser.Controller.BaseItemManager;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Lyrics;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Providers.Manager;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Tests.Enrichment;

/// <summary>
/// The real provider manager, except that images are added to the item without being downloaded or written to a file.
/// </summary>
/// <param name="httpClientFactory">The HTTP client factory.</param>
/// <param name="subtitleManager">The subtitle manager.</param>
/// <param name="configurationManager">The configuration manager.</param>
/// <param name="libraryMonitor">The library monitor.</param>
/// <param name="logger">The logger.</param>
/// <param name="fileSystem">The file system.</param>
/// <param name="appPaths">The application paths.</param>
/// <param name="libraryManager">The library manager.</param>
/// <param name="baseItemManager">The base item manager.</param>
/// <param name="lyricManager">The lyric manager.</param>
/// <param name="memoryCache">The memory cache.</param>
/// <param name="mediaSegmentManager">The media segment manager.</param>
/// <param name="similarItemsManager">The similar items manager.</param>
/// <param name="libraryScanner">The library scanner.</param>
/// <param name="itemRefresher">The item refresher.</param>
internal sealed class ProviderManagerWithoutDisk(
    IHttpClientFactory httpClientFactory,
    ISubtitleManager subtitleManager,
    IServerConfigurationManager configurationManager,
    ILibraryMonitor libraryMonitor,
    ILogger<ProviderManager> logger,
    IFileSystem fileSystem,
    IServerApplicationPaths appPaths,
    ILibraryManager libraryManager,
    IBaseItemManager baseItemManager,
    ILyricManager lyricManager,
    IMemoryCache memoryCache,
    IMediaSegmentManager mediaSegmentManager,
    ISimilarItemsManager similarItemsManager,
    Lazy<ILibraryScanner> libraryScanner,
    Lazy<IItemRefresher> itemRefresher)
    : ProviderManager(
        httpClientFactory,
        subtitleManager,
        configurationManager,
        libraryMonitor,
        logger,
        fileSystem,
        appPaths,
        libraryManager,
        baseItemManager,
        lyricManager,
        memoryCache,
        mediaSegmentManager,
        similarItemsManager,
        libraryScanner,
        itemRefresher), IProviderManager
{
    /// <summary>
    /// Gets the images that were saved, with the URL or content they were saved from.
    /// </summary>
    public List<(ImageType Type, string Source)> SavedImages { get; } = [];

    /// <summary>
    /// Gets the path that a saved image has. It is not that of a local file, because items check on the disk whether those still exist.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="type">The type of the image.</param>
    /// <returns>The path.</returns>
    public static string GetPath(BaseItem item, ImageType type) => $"http://metadata.invalid/{item.Id:N}/{type}.jpg";

    Task IProviderManager.SaveImage(BaseItem item, string url, ImageType type, int? imageIndex, CancellationToken cancellationToken)
        => Save(item, url, type, imageIndex);

    async Task IProviderManager.SaveImage(BaseItem item, Stream source, string mimeType, ImageType type, int? imageIndex, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(source);
        await Save(item, await reader.ReadToEndAsync(cancellationToken), type, imageIndex);
    }

    Task IProviderManager.SaveImage(BaseItem item, string source, string mimeType, ImageType type, int? imageIndex, bool? saveLocallyWithMedia, CancellationToken cancellationToken)
        => Save(item, source, type, imageIndex);

    Task IProviderManager.SaveImage(Stream source, string mimeType, string path) => throw new NotSupportedException();

    private Task Save(BaseItem item, string source, ImageType type, int? imageIndex)
    {
        SavedImages.Add((type, source));
        item.SetImagePath(type, imageIndex ?? 0, new() { FullName = GetPath(item, type), Exists = true });
        return Task.CompletedTask;
    }
}
