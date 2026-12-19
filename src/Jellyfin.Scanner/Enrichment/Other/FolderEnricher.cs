using System;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Enrichment.Other;

/// <summary>
/// Enriches folders that are nothing more specific.
/// </summary>
internal sealed class FolderEnricher : MetadataEnricher<Folder, ItemLookupInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="FolderEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public FolderEnricher(EnrichmentServices services)
        : base(services)
    {
    }

    /// <inheritdoc />
    public override bool CanEnrich(IdentifiedItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        // Each of these has a type of its own, and plugins can have more of them.
        return item.Item is BasePluginFolder || base.CanEnrich(item);
    }
}
