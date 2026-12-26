using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Identity;
using Jellyfin.Scanner.Persistence.Planning;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Scanner.Persistence.Aggregation;

/// <summary>
/// Keeps the people that are credited on items, and adds the provider IDs and images that come with the credits.
/// </summary>
internal sealed class PersonAggregator : ByNameAggregator<Person>
{
    private readonly IPeopleRepository _peopleRepository;

    /// <summary>
    /// Initializes a new instance of the <see cref="PersonAggregator"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="storedItems">The stored items.</param>
    /// <param name="ids">Knows the IDs that the server gives to names.</param>
    /// <param name="peopleRepository">The people repository.</param>
    public PersonAggregator(ILibraryManager libraryManager, StoredItems storedItems, IItemIdGenerator ids, IPeopleRepository peopleRepository)
        : base(libraryManager, storedItems, ids)
    {
        _peopleRepository = peopleRepository;
    }

    /// <inheritdoc />
    protected override BaseItemKind Kind => BaseItemKind.Person;

    /// <inheritdoc />
    protected override IEnumerable<string> GetNames(PersistenceOperation operation) => GetPeople(operation).Select(p => p.Name.Trim());

    /// <inheritdoc />
    protected override IReadOnlyList<string> GetStoredNames() => LibraryManager.GetPeopleNames(new InternalPeopleQuery());

    /// <inheritdoc />
    protected override string GetPath(string name) => Person.GetPath(name);

    /// <inheritdoc />
    protected override IReadOnlyList<PersistenceOperation> Aggregate(IReadOnlyList<PersistenceOperation> saves)
    {
        var inserts = base.Aggregate(saves);
        var newPersons = inserts.ToDictionary(o => o.ItemId, o => o.Item!);

        var credits = saves
            .SelectMany(GetPeople)
            .Where(p => p.ProviderIds.Count > 0 || !string.IsNullOrWhiteSpace(p.ImageUrl))
            .ToLookup(p => GetId(p.Name.Trim()));
        var storedPersons = StoredItems.GetByIds(credits.Select(c => c.Key).Where(id => !newPersons.ContainsKey(id)));
        var updates = new List<PersistenceOperation>();
        foreach (var group in credits)
        {
            if (newPersons.TryGetValue(group.Key, out var newPerson))
            {
                Update(newPerson, group);
            }
            else if (storedPersons.TryGetValue(group.Key, out var person) && Update(person, group) is var reason && reason != 0)
            {
                person.DateLastSaved = DateTime.UtcNow;
                updates.Add(new PersistenceOperation { Kind = PersistenceOperationKind.Update, ItemId = person.Id, Item = person, UpdateReason = reason });
            }
        }

        return [.. inserts, .. updates];
    }

    /// <inheritdoc />
    protected override IReadOnlyList<BaseItem> GetDead(IReadOnlyList<string> names)
    {
        var usedIds = names.Select(GetId).ToHashSet();
        var deadIds = LibraryManager.GetItemIds(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.Person] }).Where(id => !usedIds.Contains(id));
        return StoredItems.GetByIds(deadIds).Values.ToList();
    }

    /// <inheritdoc />
    protected override IEnumerable<string> GetDroppedNames(IReadOnlyList<PersistenceOperation> operations)
    {
        // The credits are not in the items. Without a result of Stage 3, they stay as they are.
        var changed = operations.Where(o => o.Kind != PersistenceOperationKind.Insert && o.Item!.SupportsPeople && (o.Source is not null || o.Kind == PersistenceOperationKind.Delete)).ToList();
        if (changed.Count == 0)
        {
            return [];
        }

        var stored = _peopleRepository.GetPeopleNamesByItems(changed.Select(o => o.ItemId).Distinct().ToList(), []);
        return changed.SelectMany(o => (stored.GetValueOrDefault(o.ItemId) ?? []).Select(n => n.Trim()).Except(GetNames(o)));
    }

    private static IEnumerable<PersonInfo> GetPeople(PersistenceOperation operation)
        => operation.Item!.SupportsPeople ? operation.Source?.People.Where(p => !string.IsNullOrWhiteSpace(p.Name)) ?? [] : [];

    private static ItemUpdateType Update(BaseItem person, IEnumerable<PersonInfo> credits)
    {
        ItemUpdateType changes = 0;
        if (person.IsLocked)
        {
            return changes;
        }

        foreach (var credit in credits)
        {
            foreach (var (provider, id) in credit.ProviderIds)
            {
                if (!string.IsNullOrEmpty(id) && !string.Equals(person.GetProviderId(provider), id, StringComparison.OrdinalIgnoreCase))
                {
                    person.SetProviderId(provider, id);
                    changes |= ItemUpdateType.MetadataDownload;
                }
            }

            if (!string.IsNullOrWhiteSpace(credit.ImageUrl) && !person.HasImage(ImageType.Primary))
            {
                person.SetImage(new ItemImageInfo { Path = credit.ImageUrl, Type = ImageType.Primary }, 0);
                changes |= ItemUpdateType.ImageUpdate;
            }
        }

        return changes;
    }
}
