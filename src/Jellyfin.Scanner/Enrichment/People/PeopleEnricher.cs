using System.Collections.Generic;
using System.Runtime.CompilerServices;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning;

namespace Jellyfin.Scanner.Enrichment.People;

/// <summary>
/// Decides who is credited on an item.
/// </summary>
internal sealed class PeopleEnricher
{
    private readonly ConditionalWeakTable<FileScanScope, KnownPeople> _knownPeople = new();
    private readonly ILibraryManager _libraryManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="PeopleEnricher"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager. Only used to read.</param>
    public PeopleEnricher(ILibraryManager libraryManager)
    {
        _libraryManager = libraryManager;
    }

    /// <summary>
    /// Gets the people of an item.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="found">The people that were found, or <c>null</c> if nothing says who they are.</param>
    /// <param name="run">The state of the enrichment.</param>
    /// <returns>The people that were found, as the library knows them, or else the stored ones.</returns>
    public IReadOnlyList<PersonInfo> GetPeople(BaseItem item, IReadOnlyList<PersonInfo>? found, EnrichmentRun run)
    {
        if (!item.SupportsPeople)
        {
            return [];
        }

        if (found is not null)
        {
            return _knownPeople.GetValue(run.Context.Scope, _ => new KnownPeople(_libraryManager)).Match(found);
        }

        // The library knows these already.
        return run.Source.ExistingItemId is null ? [] : _libraryManager.GetPeople(item);
    }
}
