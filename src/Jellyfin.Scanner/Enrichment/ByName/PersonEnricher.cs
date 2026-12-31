using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;

namespace Jellyfin.Scanner.Enrichment.ByName;

/// <summary>
/// Enriches people.
/// </summary>
internal sealed class PersonEnricher : MetadataEnricher<Person, PersonLookupInfo>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PersonEnricher"/> class.
    /// </summary>
    /// <param name="services">The services that all enrichers use.</param>
    public PersonEnricher(EnrichmentServices services)
        : base(services)
    {
    }
}
