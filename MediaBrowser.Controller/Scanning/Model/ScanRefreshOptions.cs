using System;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Providers;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// Immutable refresh settings carried by a <see cref="ScanRequest"/>.
/// </summary>
/// <remarks>
/// This is the scanner's counterpart of the mutable <see cref="MetadataRefreshOptions"/>. It holds no
/// <see cref="IDirectoryService"/>; the orchestrator creates one per scan.
/// </remarks>
public sealed record ScanRefreshOptions
{
    /// <summary>
    /// Gets the default options: only fill in missing metadata and images.
    /// </summary>
    public static ScanRefreshOptions Default { get; } = new();

    /// <summary>
    /// Gets how metadata is refreshed.
    /// </summary>
    public MetadataRefreshMode MetadataRefreshMode { get; init; } = MetadataRefreshMode.Default;

    /// <summary>
    /// Gets how images are refreshed.
    /// </summary>
    public MetadataRefreshMode ImageRefreshMode { get; init; } = MetadataRefreshMode.Default;

    /// <summary>
    /// Gets a value indicating whether existing metadata is replaced instead of merged.
    /// </summary>
    public bool ReplaceAllMetadata { get; init; }

    /// <summary>
    /// Gets a value indicating whether existing images are replaced.
    /// </summary>
    public bool ReplaceAllImages { get; init; }

    /// <summary>
    /// Gets a value indicating whether trickplay images are generated again.
    /// </summary>
    public bool RegenerateTrickplay { get; init; }

    /// <summary>
    /// Gets a value indicating whether remote metadata and image providers may be queried.
    /// When <c>false</c>, only local providers (sidecar files, embedded tags, probing) run.
    /// </summary>
    public bool EnableRemoteProviders { get; init; } = true;

    /// <summary>
    /// Gets a value indicating whether somebody has changed what is in the item, such as the songs of a playlist. Then everything that the
    /// item takes over from there is worked out again, such as the runtime and the genres.
    /// </summary>
    public bool ForceSave { get; init; }

    /// <summary>
    /// Gets the search result that somebody has chosen for the item in <see cref="ScanRequest.ItemIds"/>, if any.
    /// </summary>
    public RemoteSearchResult? SearchResult { get; init; }

    /// <summary>
    /// Takes over the settings of a metadata refresh.
    /// </summary>
    /// <param name="options">The options of the refresh.</param>
    /// <returns>The settings.</returns>
    public static ScanRefreshOptions Create(MetadataRefreshOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        return new ScanRefreshOptions
        {
            MetadataRefreshMode = options.MetadataRefreshMode,
            ImageRefreshMode = options.ImageRefreshMode,
            ReplaceAllMetadata = options.ReplaceAllMetadata,
            ReplaceAllImages = options.ReplaceAllImages,
            RegenerateTrickplay = options.RegenerateTrickplay,
            ForceSave = options.ForceSave,
            SearchResult = options.SearchResult
        };
    }
}
