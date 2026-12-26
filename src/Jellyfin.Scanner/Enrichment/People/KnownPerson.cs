using System.Collections.Generic;

namespace Jellyfin.Scanner.Enrichment.People;

/// <summary>
/// Somebody who is in the library, or will be after this scan.
/// </summary>
/// <param name="Name">The name that the ID of the person follows from.</param>
/// <param name="ProviderIds">The provider IDs.</param>
internal sealed record KnownPerson(string Name, IReadOnlyDictionary<string, string> ProviderIds);
