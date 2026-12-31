using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Scanner.Enrichment.Other;

/// <summary>
/// Enriches books.
/// </summary>
internal sealed class BookEnricher : MetadataEnricher<Book, BookInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="BookEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public BookEnricher(EnrichmentServices services)
        : base(services)
    {
    }

    /// <inheritdoc />
    protected override void MergeData(MetadataResult<Book> source, MetadataResult<Book> target, MetadataField[] lockedFields, bool replaceData, bool mergeMetadataSettings)
    {
        base.MergeData(source, target, lockedFields, replaceData, mergeMetadataSettings);

        if (replaceData || string.IsNullOrEmpty(target.Item.SeriesName))
        {
            target.Item.SeriesName = source.Item.SeriesName;
        }
    }
}
