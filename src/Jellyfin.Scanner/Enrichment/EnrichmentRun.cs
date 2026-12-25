using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.Enrichment;

/// <summary>
/// The state of enriching one item.
/// </summary>
internal sealed class EnrichmentRun
{
    /// <summary>
    /// Initializes a new instance of the <see cref="EnrichmentRun"/> class.
    /// </summary>
    /// <param name="source">The identified item.</param>
    /// <param name="context">The scan context.</param>
    /// <param name="options">The options.</param>
    public EnrichmentRun(IdentifiedItem source, ScanContext context, EnrichmentOptions options)
    {
        Source = source;
        Context = context;
        Options = options;
        Children = source.IsContainer ? context.Scope.TakeEnrichedChildren(source.Item.Id) : [];
        HasChangedContent = source.IsContainer && context.Scope.HasChangedContent(source.Item.Id);

        var refresh = options.RefreshOptions;
        RefreshOptions = new MetadataRefreshOptions(context.DirectoryService)
        {
            MetadataRefreshMode = refresh.MetadataRefreshMode,
            ImageRefreshMode = refresh.ImageRefreshMode,
            ReplaceAllMetadata = refresh.ReplaceAllMetadata,
            ReplaceAllImages = refresh.ReplaceAllImages,
            RegenerateTrickplay = refresh.RegenerateTrickplay,
            ForceSave = refresh.ForceSave,
            EnableRemoteContentProbe = options.AllowRemoteProbe,
            RemoveOldMetadata = refresh.ReplaceAllMetadata,

            // Seasons and episodes are looked up by the IDs of the series. Nothing else in a folder is what somebody has chosen.
            SearchResult = source.Item is Season or Episode || context.Request.ItemIds.Contains(source.Item.Id) ? refresh.SearchResult : null
        };
    }

    /// <summary>
    /// Gets the identified item.
    /// </summary>
    public IdentifiedItem Source { get; }

    /// <summary>
    /// Gets the scan context.
    /// </summary>
    public ScanContext Context { get; }

    /// <summary>
    /// Gets what is in the container and was enriched before it in this scan.
    /// </summary>
    public IReadOnlyList<BaseItem> Children { get; }

    /// <summary>
    /// Gets a value indicating whether something in the container, at any depth, is new or changed.
    /// </summary>
    public bool HasChangedContent { get; }

    /// <summary>
    /// Gets the options of the scan.
    /// </summary>
    public EnrichmentOptions Options { get; }

    /// <summary>
    /// Gets the same options in the form that providers receive. Every item has its own, because providers can change them.
    /// </summary>
    public MetadataRefreshOptions RefreshOptions { get; }

    /// <summary>
    /// Gets or sets a value indicating whether the item was never refreshed successfully.
    /// </summary>
    public bool IsFirstRefresh { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the item is due for a refresh, although nobody asked for one.
    /// </summary>
    public bool RequiresRefresh { get; set; }

    /// <summary>
    /// Gets or sets the size and dates that the file had before anything in it was read, or <c>null</c> if there is no file.
    /// </summary>
    public FileSystemMetadata? FileInfo { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the file is another one than the stored one. In a refresh, only this stage looks at it.
    /// </summary>
    public bool WasFileModified { get; set; }

    /// <summary>
    /// Gets a value indicating whether a refresh of everything was requested.
    /// </summary>
    public bool IsForced => RefreshOptions.ReplaceAllMetadata || RefreshOptions.MetadataRefreshMode == MetadataRefreshMode.FullRefresh;

    /// <summary>
    /// Gets a value indicating whether the item is refreshed as a whole, rather than only where something changed.
    /// </summary>
    public bool IsFullRefresh => IsForced || IsFirstRefresh || RequiresRefresh;

    /// <summary>
    /// Gets a value indicating whether the file is not stored as it is now.
    /// </summary>
    public bool IsFileNewOrChanged => WasFileModified || Source.File is { ChangeKind: not FileChangeKind.Unchanged };

    /// <summary>
    /// Gets a value indicating whether the item was loaded from the database for a refresh, and not found by a scan of files.
    /// </summary>
    public bool IsRefreshOfStoredItem => Context.Request.Mode is ScanMode.EnrichMetadata or ScanMode.EnrichImages;
}
