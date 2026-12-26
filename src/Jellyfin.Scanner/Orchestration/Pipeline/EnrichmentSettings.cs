using System;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.Orchestration.Pipeline;

/// <summary>
/// Works out the options of Stage 3 from those of the request.
/// </summary>
internal static class EnrichmentSettings
{
    /// <summary>
    /// Creates the options for an item. If the scan is limited to a folder, what is around that, such as the series of a season, goes through
    /// Stage 3 as well. Nobody has asked to refresh it, so it keeps its metadata.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <returns>The options.</returns>
    public static EnrichmentOptions Create(ScanItem item, IFileSystem fileSystem)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(fileSystem);

        var options = Create(item.Context);
        return IncludesMoreThanDefault(options.RefreshOptions) && !IsInScope(item, fileSystem)
            ? options with { RefreshOptions = Limit(options.RefreshOptions, item.Source.Item) }
            : options;
    }

    /// <summary>
    /// Creates the options for something that is not an item yet.
    /// </summary>
    /// <param name="context">The scan context.</param>
    /// <returns>The options.</returns>
    public static EnrichmentOptions Create(ScanContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var isImagesOnly = context.Request.Mode == ScanMode.EnrichImages;
        var refresh = context.Request.RefreshOptions;
        return new EnrichmentOptions
        {
            CorrelationId = context.CorrelationId,
            LibraryOptions = context.LibraryOptions,
            AllowMediaProbe = !isImagesOnly,
            RefreshOptions = isImagesOnly ? refresh with { MetadataRefreshMode = MetadataRefreshMode.None, ReplaceAllMetadata = false } : refresh
        };
    }

    private static bool IncludesMoreThanDefault(ScanRefreshOptions options)
        => options.MetadataRefreshMode > MetadataRefreshMode.Default
            || options.ImageRefreshMode > MetadataRefreshMode.Default
            || options.ReplaceAllMetadata
            || options.ReplaceAllImages;

    // An item without a path, such as a season without a folder, is where the innermost folder around it is.
    private static bool IsInScope(ScanItem item, IFileSystem fileSystem)
    {
        var root = item.Context.Root;
        if (root.StartPath is not { } start)
        {
            return true;
        }

        var path = item.Source.Containers.Select(c => c.Item.Path).Append(item.Source.Item.Path).LastOrDefault(p => !string.IsNullOrEmpty(p)) ?? root.Path;
        return fileSystem.AreEqual(start, path) || fileSystem.ContainsSubPath(start, path);
    }

    // The default would ask the providers again for an album, because its songs were refreshed, and replace what somebody has edited. Without
    // them, it still follows its songs and its files. Only something new needs them.
    private static ScanRefreshOptions Limit(ScanRefreshOptions options, BaseItem item)
    {
        var limit = item.DateLastRefreshed == default ? MetadataRefreshMode.Default : MetadataRefreshMode.ValidationOnly;
        return new ScanRefreshOptions
        {
            MetadataRefreshMode = options.MetadataRefreshMode < limit ? options.MetadataRefreshMode : limit,
            ImageRefreshMode = options.ImageRefreshMode < limit ? options.ImageRefreshMode : limit,
            EnableRemoteProviders = options.EnableRemoteProviders
        };
    }
}
