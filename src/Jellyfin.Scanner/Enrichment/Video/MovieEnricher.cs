using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Scanner.Enrichment.Video;

/// <summary>
/// Enriches movies.
/// </summary>
internal sealed class MovieEnricher : MetadataEnricher<Movie, MovieInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MovieEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public MovieEnricher(EnrichmentServices services)
        : base(services)
    {
    }

    /// <inheritdoc />
    protected override void MergeData(MetadataResult<Movie> source, MetadataResult<Movie> target, MetadataField[] lockedFields, bool replaceData, bool mergeMetadataSettings)
    {
        base.MergeData(source, target, lockedFields, replaceData, mergeMetadataSettings);

        if (replaceData || string.IsNullOrEmpty(target.Item.CollectionName))
        {
            target.Item.CollectionName = source.Item.CollectionName;
        }
    }
}
