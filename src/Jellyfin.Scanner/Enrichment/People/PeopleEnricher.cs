using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Jellyfin.Scanner.Identity;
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
    private readonly IItemIdGenerator _ids;
    private readonly PreloadedItems _preloadedItems;

    /// <summary>
    /// Initializes a new instance of the <see cref="PeopleEnricher"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager. Only used to read.</param>
    /// <param name="ids">Knows the IDs that the server gives to names.</param>
    /// <param name="preloadedItems">The items that were loaded in advance.</param>
    public PeopleEnricher(ILibraryManager libraryManager, IItemIdGenerator ids, PreloadedItems preloadedItems)
    {
        _libraryManager = libraryManager;
        _ids = ids;
        _preloadedItems = preloadedItems;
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
            return _knownPeople.GetValue(run.Context.Scope, _ => new KnownPeople(_libraryManager, _ids)).Match(found);
        }

        // The library knows these already.
        if (run.Source.ExistingItemId is null)
        {
            return [];
        }

        return _preloadedItems.TryGet(run.Source, out var preloaded) ? preloaded.People : _libraryManager.GetPeople(item);
    }
}
