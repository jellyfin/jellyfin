#pragma warning disable RS0030 // Do not use banned APIs
#pragma warning disable CA1304 // Specify CultureInfo
#pragma warning disable CA1311 // Specify a culture or use an invariant version
#pragma warning disable CA1862 // Use the 'StringComparison' method overloads to perform case-insensitive string comparisons

using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Entities;
using Microsoft.EntityFrameworkCore;

namespace Jellyfin.Server.Implementations.Item;

/// <summary>
/// Saves who is credited on items.
/// </summary>
/// <remarks>
/// The number of queries does not depend on the number of items.
/// </remarks>
internal static class PeopleWriter
{
    /// <summary>
    /// Gets the items whose credits differ from what is stored.
    /// </summary>
    /// <param name="context">The database context.</param>
    /// <param name="peopleByItem">The complete list of people of each item, by the ID of the item.</param>
    /// <returns>The IDs of the items.</returns>
    public static IReadOnlyList<Guid> GetChanges(JellyfinDbContext context, IReadOnlyDictionary<Guid, IReadOnlyList<PersonInfo>> peopleByItem)
        => GetChanges(peopleByItem.ToDictionary(e => e.Key, e => GetCredits(e.Value)), ReadMaps(context.PeopleBaseItemMap.AsNoTracking(), peopleByItem));

    /// <summary>
    /// Replaces the stored credits of items. Credits that no item has any more are deleted.
    /// </summary>
    /// <param name="context">The database context. The caller owns the transaction.</param>
    /// <param name="peopleByItem">The complete list of people of each item, by the ID of the item.</param>
    public static void Save(JellyfinDbContext context, IReadOnlyDictionary<Guid, IReadOnlyList<PersonInfo>> peopleByItem)
    {
        var credits = peopleByItem.ToDictionary(e => e.Key, e => GetCredits(e.Value));
        var storedMaps = ReadMaps(context.PeopleBaseItemMap, peopleByItem);
        var changedIds = GetChanges(credits, storedMaps);
        if (changedIds.Count == 0)
        {
            return;
        }

        var persons = SavePersons(context, changedIds.SelectMany(id => credits[id]));
        var droppedIds = new HashSet<Guid>();
        foreach (var itemId in changedIds)
        {
            var remaining = new List<PeopleBaseItemMap>();
            var mapsByCredit = new Dictionary<(string Name, string Type, string Role), PeopleBaseItemMap>();
            foreach (var map in storedMaps[itemId])
            {
                if (!mapsByCredit.TryAdd(GetKey(map), map))
                {
                    remaining.Add(map);
                }
            }

            var listOrder = 0;
            foreach (var credit in credits[itemId])
            {
                if (mapsByCredit.Remove(credit.Key, out var map))
                {
                    map.ListOrder = listOrder;
                    map.SortOrder = credit.Person.SortOrder;
                }
                else
                {
                    context.PeopleBaseItemMap.Add(new PeopleBaseItemMap
                    {
                        Item = null!,
                        ItemId = itemId,
                        People = null!,
                        PeopleId = persons[(credit.Key.Name, credit.Key.Type)],
                        ListOrder = listOrder,
                        SortOrder = credit.Person.SortOrder,
                        Role = credit.Person.Role
                    });
                }

                listOrder++;
            }

            remaining.AddRange(mapsByCredit.Values);
            droppedIds.UnionWith(remaining.Select(m => m.PeopleId));
            context.PeopleBaseItemMap.RemoveRange(remaining);
        }

        context.SaveChanges();

        // Nothing else ever deletes a credit row, so one left without a single mapping outlives the
        // credit it stood for: it keeps a person of that name off the dead-person sweep, which only
        // sees items no credit names, and keeps the name in every by-name list. That is how a credit
        // a provider dropped, or one a broken provider result invented, becomes impossible to clean up.
        if (droppedIds.Count > 0)
        {
            context.Peoples
                .WhereOneOrMany(droppedIds.ToArray(), e => e.Id)
                .Where(e => !context.PeopleBaseItemMap.Any(f => f.PeopleId == e.Id))
                .ExecuteDelete();
        }
    }

    // Several providers can provide the same credit, so they are compared without regard to case. The role is part of the
    // key because one person can hold several credits of the same type on an item, e.g. a Writer credited for both the
    // Novel and the Screenplay.
    private static Credit[] GetCredits(IReadOnlyList<PersonInfo> people)
    {
        foreach (var person in people)
        {
            person.Name = person.Name.Trim();
            person.Role = person.Role?.Trim() ?? string.Empty;
        }

        return people
            .Select(p => new Credit((p.Name.ToLowerInvariant(), p.Type.ToString(), p.Role.ToLowerInvariant()), p))
            .DistinctBy(c => c.Key)
            .ToArray();
    }

    private static (string Name, string Type, string Role) GetKey(PeopleBaseItemMap map)
        => (map.People.Name.ToLowerInvariant(), map.People.PersonType ?? string.Empty, map.Role?.ToLowerInvariant() ?? string.Empty);

    private static ILookup<Guid, PeopleBaseItemMap> ReadMaps(IQueryable<PeopleBaseItemMap> maps, IReadOnlyDictionary<Guid, IReadOnlyList<PersonInfo>> peopleByItem)
        => maps
            .Include(e => e.People)
            .WhereOneOrMany(peopleByItem.Keys.ToArray(), e => e.ItemId)
            .ToList()
            .ToLookup(e => e.ItemId);

    private static List<Guid> GetChanges(Dictionary<Guid, Credit[]> credits, ILookup<Guid, PeopleBaseItemMap> storedMaps)
        => credits
            .Where(e => !AreStored(e.Value, storedMaps[e.Key].ToList()))
            .Select(e => e.Key)
            .ToList();

    private static bool AreStored(Credit[] credits, List<PeopleBaseItemMap> maps)
    {
        if (credits.Length != maps.Count)
        {
            return false;
        }

        var positions = credits.Select((c, i) => (c.Key, Position: i)).ToDictionary(c => c.Key, c => c.Position);
        return maps.All(m => positions.TryGetValue(GetKey(m), out var position)
            && m.ListOrder == position
            && m.SortOrder == credits[position].Person.SortOrder);
    }

    private static Dictionary<(string Name, string Type), Guid> SavePersons(JellyfinDbContext context, IEnumerable<Credit> credits)
    {
        // The Peoples table can hold case-only duplicates, so the first match per key is kept.
        var result = new Dictionary<(string Name, string Type), Guid>();

        // Query each person type separately so SQLite can use IX_Peoples_NameLower.
        // Combining the two fields into `lower(Name) || '-' || PersonType` forces a full
        // scan of Peoples for every media item, which is prohibitive during a large import.
        foreach (var group in credits.GroupBy(c => c.Key.Type, StringComparer.Ordinal))
        {
            var type = group.Key;
            var persons = group.DistinctBy(c => c.Key.Name).ToList();
            var names = persons.Select(c => c.Key.Name).ToArray();
            foreach (var stored in context.Peoples.AsNoTracking().Where(e => e.PersonType == type).WhereOneOrMany(names, e => e.Name.ToLower()).Select(e => new { e.Id, e.Name }))
            {
                result.TryAdd((stored.Name.ToLowerInvariant(), type), stored.Id);
            }

            foreach (var (key, person) in persons)
            {
                if (!result.ContainsKey((key.Name, type)))
                {
                    // Not the ID of the person info, which can be that of the same person in another role.
                    var entity = new People { Id = Guid.NewGuid(), Name = person.Name, PersonType = type };
                    context.Peoples.Add(entity);
                    result.Add((key.Name, type), entity.Id);
                }
            }
        }

        context.SaveChanges();
        return result;
    }

    private sealed record Credit((string Name, string Type, string Role) Key, PersonInfo Person);
}
