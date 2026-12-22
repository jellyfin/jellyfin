using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Querying;
using Microsoft.EntityFrameworkCore;

namespace Jellyfin.Server.Implementations.Item;
#pragma warning disable RS0030 // Do not use banned APIs
#pragma warning disable CA1304 // Specify CultureInfo
#pragma warning disable CA1311 // Specify a culture or use an invariant version
#pragma warning disable CA1862 // Use the 'StringComparison' method overloads to perform case-insensitive string comparisons

/// <summary>
/// Manager for handling people.
/// </summary>
/// <param name="dbProvider">Efcore Factory.</param>
/// <param name="itemTypeLookup">Items lookup service.</param>
/// <param name="queryHelpers">Shared item query helpers.</param>
/// <remarks>
/// Initializes a new instance of the <see cref="PeopleRepository"/> class.
/// </remarks>
public class PeopleRepository(IDbContextFactory<JellyfinDbContext> dbProvider, IItemTypeLookup itemTypeLookup, IItemQueryHelpers queryHelpers) : IPeopleRepository
{
    private readonly IDbContextFactory<JellyfinDbContext> _dbProvider = dbProvider;

    /// <inheritdoc/>
    public QueryResult<PersonInfo> GetPeople(InternalPeopleQuery filter)
    {
        using var context = _dbProvider.CreateDbContext();
        var dbQuery = TranslateQuery(context.Peoples.AsNoTracking(), context, filter);
        int? distinctNameCount = null;

        // Include PeopleBaseItemMap
        if (!filter.ItemId.IsEmpty())
        {
            dbQuery = dbQuery.Include(p => p.BaseItems!.Where(m => m.ItemId == filter.ItemId))
                .OrderBy(e => e.BaseItems!.Where(m => m.ItemId == filter.ItemId).Min(m => m.ListOrder))
                .ThenBy(e => e.PersonType)
                .ThenBy(e => e.Name);
        }
        else
        {
            // Collapsed on the person item, because /Persons lists people rather than spellings.
            // A credit with no item yet has only its clean name to go by.
            var candidates = dbQuery;
            dbQuery = candidates
                .Where(p => !candidates.Any(other => other.Id < p.Id
                    && ((p.ItemId != Guid.Empty && other.ItemId == p.ItemId)
                        || (p.ItemId == Guid.Empty && other.ItemId == Guid.Empty && other.CleanName == p.CleanName))))
                .OrderBy(e => e.CleanName);

            if (filter.EnableTotalRecordCount)
            {
                distinctNameCount = candidates.Where(e => e.ItemId != Guid.Empty).Select(e => e.ItemId).Distinct().Count()
                    + candidates.Where(e => e.ItemId == Guid.Empty).Select(e => e.CleanName).Distinct().Count();
            }
        }

        var count = 0;
        if (filter.EnableTotalRecordCount)
        {
            count = distinctNameCount ?? dbQuery.Count();
        }

        if (filter.StartIndex.HasValue && filter.StartIndex > 0)
        {
            dbQuery = dbQuery.Skip(filter.StartIndex.Value);
        }

        if (filter.Limit > 0)
        {
            dbQuery = dbQuery.Take(filter.Limit);
        }

        return new QueryResult<PersonInfo>
        {
            StartIndex = filter.StartIndex ?? 0,
            TotalRecordCount = count,
            Items = dbQuery.AsEnumerable().SelectMany(MapCredits).ToArray(),
        };
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> GetPeopleNames(InternalPeopleQuery filter)
    {
        using var context = _dbProvider.CreateDbContext();

        IQueryable<string> dbQuery = TranslateQuery(context.Peoples.AsNoTracking(), context, filter)
            .Select(e => e.Name)
            .Distinct()
            .OrderBy(e => e);

        if (filter.StartIndex.HasValue && filter.StartIndex > 0)
        {
            dbQuery = dbQuery.Skip(filter.StartIndex.Value);
        }

        if (filter.Limit > 0)
        {
            dbQuery = dbQuery.Take(filter.Limit);
        }

        return dbQuery.ToArray();
    }

    /// <inheritdoc />
    public void UpdatePeople(Guid itemId, IReadOnlyList<PersonInfo> people)
    {
        foreach (var person in people)
        {
            person.Name = person.Name.Trim();
            person.Role = person.Role?.Trim() ?? string.Empty;
        }

        // Projected once so neither the normalisation nor the enum formatting repeats per candidate.
        // The resolved item is part of the identity: one name can be two people, and each owns a row.
        var credits = people.Select(e => (
            Person: e,
            ItemId: e.PersonItemId,
            CleanName: e.Name.GetCleanValue(),
            PersonType: e.Type.ToString(),
            LoweredRole: e.Role.ToLowerInvariant()));

        // multiple metadata providers can provide the _same_ credit; dedupe on the clean name.
        // The role is part of the key because one person can hold several credits of the same type
        // on an item, e.g. a Writer credited for both the Novel and the Screenplay.
        var distinctCredits = credits.DistinctBy(e => (e.ItemId, e.CleanName, e.PersonType, e.LoweredRole)).ToArray();

        var distinctPersons = distinctCredits.DistinctBy(e => (e.ItemId, e.CleanName, e.PersonType)).ToArray();

        using var context = _dbProvider.CreateDbContext();
        var existingMaps = context.PeopleBaseItemMap
            .AsNoTracking()
            .Include(e => e.People)
            .Where(e => e.ItemId == itemId)
            .ToList();

        // Most library scans refresh unchanged local metadata. Avoid opening a write
        // transaction when the item's people mappings, order and roles are unchanged.
        var incomingCredits = distinctCredits
            .Select((credit, index) => new
            {
                Key = (credit.ItemId, credit.CleanName, credit.PersonType, credit.LoweredRole),
                Role = credit.Person.Role,
                ListOrder = index,
                SortOrder = credit.Person.SortOrder
            })
            .ToDictionary(e => e.Key);
        var mappingsAreUnchanged = existingMaps.Count == incomingCredits.Count
            && existingMaps.All(map =>
                incomingCredits.TryGetValue(
                    (map.People.ItemId, map.People.CleanName, map.People.PersonType ?? string.Empty, map.Role?.ToLowerInvariant() ?? string.Empty),
                    out var incoming)
                && map.ListOrder == incoming.ListOrder
                && map.SortOrder == incoming.SortOrder
                && string.Equals(map.Role ?? string.Empty, incoming.Role, StringComparison.OrdinalIgnoreCase));

        if (mappingsAreUnchanged)
        {
            return;
        }

        using var transaction = context.Database.BeginTransaction();
        // The fast-path snapshot was read before acquiring the write transaction. Reload
        // tracked mappings inside it so a concurrent refresh cannot leave stale credits.
        existingMaps = context.PeopleBaseItemMap
            .Include(e => e.People)
            .Where(e => e.ItemId == itemId)
            .ToList();

        var cleanNames = distinctPersons.Select(e => e.CleanName).Distinct().ToArray();
        var existingPersons = context.Peoples
            .Where(p => cleanNames.Contains(p.CleanName))
            .ToArray();

        // This person's row, or one still waiting for an item, which a resolved credit adopts.
        People? MatchRow((Guid ItemId, string CleanName, string PersonType) credit)
        {
            var named = existingPersons.Where(e =>
                string.Equals(e.CleanName, credit.CleanName, StringComparison.Ordinal)
                && string.Equals(e.PersonType ?? string.Empty, credit.PersonType, StringComparison.Ordinal));

            return named.FirstOrDefault(e => e.ItemId.Equals(credit.ItemId))
                ?? (credit.ItemId.IsEmpty() ? null : named.FirstOrDefault(e => e.ItemId.IsEmpty()));
        }

        var personsEntities = new Dictionary<(Guid ItemId, string CleanName, string PersonType), People>();
        var toAdd = new List<People>();
        foreach (var person in distinctPersons)
        {
            var key = (person.ItemId, person.CleanName, person.PersonType);
            var row = MatchRow(key);
            if (row is null)
            {
                row = Map(person.Person);
                toAdd.Add(row);
            }
            else if (row.ItemId.IsEmpty())
            {
                row.ItemId = person.ItemId;
            }

            personsEntities[key] = row;
        }

        context.Peoples.AddRange(toAdd);
        context.SaveChanges();

        var existingMapsByCredit = new Dictionary<(Guid PeopleId, string LoweredRole), PeopleBaseItemMap>();
        foreach (var map in existingMaps)
        {
            existingMapsByCredit.TryAdd((map.PeopleId, map.Role?.ToLowerInvariant() ?? string.Empty), map);
        }

        var listOrder = 0;

        foreach (var credit in distinctCredits)
        {
            var entityPerson = personsEntities[(credit.ItemId, credit.CleanName, credit.PersonType)];
            if (existingMapsByCredit.TryGetValue((entityPerson.Id, credit.LoweredRole), out var existingMap))
            {
                // Update the order for existing mappings
                existingMap.ListOrder = listOrder;
                existingMap.SortOrder = credit.Person.SortOrder;
                // person mapping already exists so remove from list
                existingMaps.Remove(existingMap);
            }
            else
            {
                context.PeopleBaseItemMap.Add(new PeopleBaseItemMap()
                {
                    Item = null!,
                    ItemId = itemId,
                    People = null!,
                    PeopleId = entityPerson.Id,
                    ListOrder = listOrder,
                    SortOrder = credit.Person.SortOrder,
                    Role = credit.Person.Role
                });
            }

            listOrder++;
        }

        var droppedCredits = existingMaps.Select(e => e.PeopleId).Distinct().ToArray();
        context.PeopleBaseItemMap.RemoveRange(existingMaps);

        context.SaveChanges();

        // Nothing else ever deletes a credit row, so one left without a single mapping outlives the
        // credit it stood for: it keeps a person of that name off the dead-person sweep, which only
        // sees items no credit names, and keeps the name in every by-name list. That is how a credit
        // a provider dropped, or one a broken provider result invented, becomes impossible to clean up.
        DeleteCreditsWithoutMapping(context, droppedCredits);

        context.SaveChanges();
        transaction.Commit();
    }

    /// <inheritdoc/>
    public int DeleteOrphanedCredits()
    {
        using var context = _dbProvider.CreateDbContext();

        return DeleteCreditsWithoutMapping(context, null);
    }

    // A null candidate list sweeps every credit, anything else only the ones just unmapped.
    private int DeleteCreditsWithoutMapping(JellyfinDbContext context, IReadOnlyList<Guid>? candidates)
    {
        if (candidates is not null && candidates.Count == 0)
        {
            return 0;
        }

        var credits = candidates is null
            ? context.Peoples.AsQueryable()
            : context.Peoples.WhereOneOrMany(candidates, e => e.Id);

        return credits.Where(e => !context.PeopleBaseItemMap.Any(f => f.PeopleId == e.Id)).ExecuteDelete();
    }

    /// <inheritdoc/>
    public IReadOnlyList<PersonInfo> GetUnlinkedCredits()
    {
        using var context = _dbProvider.CreateDbContext();

        // The kind decides what the credit belongs to: an Artist resolves to a MusicArtist.
        var rows = context.Peoples
            .AsNoTracking()
            .Where(p => !context.BaseItems.Any(b => b.Id == p.ItemId))
            .Select(p => new { p.Name, p.PersonType })
            .Distinct()
            .ToArray();

        var credits = new List<PersonInfo>(rows.Length);
        foreach (var row in rows)
        {
            // Anything that is not a kind's name, numbers included, is a plain person credit.
            var credit = new PersonInfo { Name = row.Name };
            if (!string.IsNullOrEmpty(row.PersonType)
                && !char.IsDigit(row.PersonType[0])
                && Enum.TryParse<PersonKind>(row.PersonType, out var kind))
            {
                credit.Type = kind;
            }

            credits.Add(credit);
        }

        return credits;
    }

    /// <inheritdoc/>
    public int LinkCreditsToItem(string name, PersonKind kind, Guid itemId)
    {
        var cleanName = name.GetCleanValue();
        string[] artistKinds = [nameof(PersonKind.Artist), nameof(PersonKind.AlbumArtist)];
        var isArtist = artistKinds.Contains(kind.ToString());

        using var context = _dbProvider.CreateDbContext();

        // On the side of the kind as well as the name, or a Composer credit would be pointed at a
        // MusicArtist. Only the side: a type that parses to no kind still has to be linked somewhere.
        return context.Peoples
            .Where(p => p.CleanName == cleanName
                && (p.PersonType != null && artistKinds.Contains(p.PersonType)) == isArtist
                && !context.BaseItems.Any(b => b.Id == p.ItemId))
            .ExecuteUpdate(s => s.SetProperty(p => p.ItemId, itemId));
    }

    /// <inheritdoc/>
    public IReadOnlyDictionary<Guid, IReadOnlyList<string>> GetPeopleNamesByItems(IReadOnlyList<Guid> itemIds, IReadOnlyList<string> personTypes)
    {
        using var context = _dbProvider.CreateDbContext();
        var query = context.PeopleBaseItemMap
            .AsNoTracking()
            .WhereOneOrMany(itemIds, m => m.ItemId);

        if (personTypes.Count > 0)
        {
            query = query.Where(m => personTypes.Contains(m.People.PersonType));
        }

        var rows = query
            .OrderBy(m => m.ListOrder)
            .Select(m => new { m.ItemId, m.People.Name })
            .ToList();

        var result = new Dictionary<Guid, IReadOnlyList<string>>();
        foreach (var group in rows.GroupBy(r => r.ItemId))
        {
            var names = group
                .Select(r => r.Name)
                .Where(name => !string.IsNullOrEmpty(name))
                .Distinct()
                .ToArray();

            if (names.Length > 0)
            {
                result[group.Key] = names;
            }
        }

        return result;
    }

    /// <inheritdoc/>
    public IReadOnlyDictionary<Guid, IReadOnlyList<PersonInfo>> GetPeopleByItems(IReadOnlyList<Guid> itemIds)
    {
        using var context = _dbProvider.CreateDbContext();
        var rows = context.PeopleBaseItemMap
            .AsNoTracking()
            .WhereOneOrMany(itemIds, m => m.ItemId)
            .OrderBy(m => m.ListOrder)
            .Select(m => new
            {
                m.ItemId,
                m.Role,
                m.SortOrder,
                m.People.Id,
                PersonItemId = m.People.ItemId,
                m.People.Name,
                m.People.PersonType
            })
            .ToList();

        var result = new Dictionary<Guid, IReadOnlyList<PersonInfo>>();
        foreach (var group in rows.GroupBy(r => r.ItemId))
        {
            var people = new List<PersonInfo>();
            foreach (var row in group)
            {
                var personInfo = new PersonInfo
                {
                    ItemId = row.ItemId,
                    Id = row.Id,
                    PersonItemId = row.PersonItemId,
                    Name = row.Name,
                    Role = row.Role,
                    SortOrder = row.SortOrder
                };
                if (Enum.TryParse<PersonKind>(row.PersonType, out var kind))
                {
                    personInfo.Type = kind;
                }

                people.Add(personInfo);
            }

            result[group.Key] = people;
        }

        return result;
    }

    private IEnumerable<PersonInfo> MapCredits(People people)
    {
        var mappings = people.BaseItems;
        if (mappings is null || mappings.Count == 0)
        {
            return [Map(people, null)];
        }

        return mappings.OrderBy(m => m.ListOrder).Select(m => Map(people, m));
    }

    private PersonInfo Map(People people, PeopleBaseItemMap? mapping)
    {
        var personInfo = new PersonInfo()
        {
            Id = people.Id,
            PersonItemId = people.ItemId,
            Name = people.Name,
            Role = mapping?.Role,
            SortOrder = mapping?.SortOrder
        };
        if (Enum.TryParse<PersonKind>(people.PersonType, out var kind))
        {
            personInfo.Type = kind;
        }

        return personInfo;
    }

    private People Map(PersonInfo people)
    {
        var personInfo = new People()
        {
            Name = people.Name,
            CleanName = people.Name.GetCleanValue(),
            ItemId = people.PersonItemId,
            PersonType = people.Type.ToString(),
            Id = people.Id,
        };

        return personInfo;
    }

    private IQueryable<People> TranslateQuery(IQueryable<People> query, JellyfinDbContext context, InternalPeopleQuery filter)
    {
        if (filter.User is not null && filter.IsFavorite.HasValue)
        {
            var personType = itemTypeLookup.BaseItemKindNames[BaseItemKind.Person];
            var userId = filter.User.Id;
            var isFavorite = filter.IsFavorite.Value;
            var favoriteItemIds = context.UserData
                .Where(u => u.UserId.Equals(userId) && u.IsFavorite == isFavorite)
                .Select(u => u.ItemId);

            var favoritePersonIds = context.BaseItems
                .Where(b => b.Type == personType && favoriteItemIds.Contains(b.Id))
                .Select(b => b.Id);

            query = query.Where(e => favoritePersonIds.Contains(e.ItemId));
        }

        if (filter.AccessFilter is not null)
        {
            // Keep only people credited on at least one item the user can see.
            var accessibleItems = queryHelpers.ApplyAccessFiltering(context, context.BaseItems.AsNoTracking(), filter.AccessFilter);
            query = query.Where(e => context.PeopleBaseItemMap
                .Any(m => m.PeopleId == e.Id && accessibleItems.Any(i => i.Id == m.ItemId)));
        }

        if (filter.MustHaveItem)
        {
            // A credit with no by-name item behind it cannot be handed back as one.
            query = query.Where(e => context.BaseItems.Any(b => b.Id == e.ItemId));
        }

        if (!filter.ItemId.IsEmpty())
        {
            var itemId = filter.ItemId;
            query = query.Where(e => context.PeopleBaseItemMap
                .Where(m => m.ItemId.Equals(itemId))
                .Select(m => m.PeopleId)
                .Contains(e.Id));
        }

        if (filter.ParentId != null)
        {
            // Seek the credits through IX_AncestorIds_ParentItemId_ItemId; a correlated EXISTS walks every person.
            var parentId = filter.ParentId.Value;
            var descendantIds = context.AncestorIds
                .Where(a => a.ParentItemId == parentId)
                .Select(a => a.ItemId);
            var creditedPeopleIds = context.PeopleBaseItemMap
                .Where(m => descendantIds.Contains(m.ItemId))
                .Select(m => m.PeopleId);
            query = query.Where(e => creditedPeopleIds.Contains(e.Id));
        }

        if (!filter.AppearsInItemId.IsEmpty())
        {
            var appearsInItemId = filter.AppearsInItemId;
            query = query.Where(e => context.PeopleBaseItemMap
                .Where(m => m.ItemId.Equals(appearsInItemId))
                .Select(m => m.PeopleId)
                .Contains(e.Id));
        }

        var queryPersonTypes = filter.PersonTypes.Where(IsValidPersonType).ToList();
        if (queryPersonTypes.Count > 0)
        {
            query = query.Where(e => queryPersonTypes.Contains(e.PersonType));
        }

        var queryExcludePersonTypes = filter.ExcludePersonTypes.Where(IsValidPersonType).ToList();

        if (queryExcludePersonTypes.Count > 0)
        {
            query = query.Where(e => !queryExcludePersonTypes.Contains(e.PersonType));
        }

        if (filter.MaxListOrder.HasValue && !filter.ItemId.IsEmpty())
        {
            query = query.Where(e => e.BaseItems!.Any(w => w.ItemId == filter.ItemId && w.ListOrder <= filter.MaxListOrder.Value));
        }

        // A value with no letter or digit cleans to nothing, so it is matched against the name as written.
        if (!string.IsNullOrWhiteSpace(filter.NameContains))
        {
            var value = filter.NameContains.GetCleanValue();
            if (value.Length > 0)
            {
                // A renamed person keeps the spelling of its credits, so the name it carries now is looked up too.
                var personType = itemTypeLookup.BaseItemKindNames[BaseItemKind.Person];
                var namedPersonIds = context.BaseItems
                    .Where(b => b.Type == personType && b.CleanName!.Contains(value))
                    .Select(b => b.Id);
                query = query.Where(e => e.CleanName.Contains(value) || namedPersonIds.Contains(e.ItemId));
            }
            else
            {
                query = query.Where(e => e.Name.Contains(filter.NameContains));
            }
        }

        if (!string.IsNullOrWhiteSpace(filter.NameStartsWith))
        {
            var value = filter.NameStartsWith.GetCleanValue();
            query = value.Length > 0
                ? query.Where(e => e.CleanName.StartsWith(value))
                : query.Where(e => e.Name.StartsWith(filter.NameStartsWith));
        }

        if (!string.IsNullOrWhiteSpace(filter.NameLessThan))
        {
            var value = filter.NameLessThan.GetCleanValue();
            query = value.Length > 0
                ? query.Where(e => e.CleanName.CompareTo(value) < 0)
                : query.Where(e => e.Name.CompareTo(filter.NameLessThan) < 0);
        }

        if (!string.IsNullOrWhiteSpace(filter.NameStartsWithOrGreater))
        {
            var value = filter.NameStartsWithOrGreater.GetCleanValue();
            query = value.Length > 0
                ? query.Where(e => e.CleanName.CompareTo(value) >= 0)
                : query.Where(e => e.Name.CompareTo(filter.NameStartsWithOrGreater) >= 0);
        }

        return query;
    }

    private bool IsAlphaNumeric(string str)
    {
        if (string.IsNullOrWhiteSpace(str))
        {
            return false;
        }

        for (int i = 0; i < str.Length; i++)
        {
            if (!char.IsLetter(str[i]) && !char.IsNumber(str[i]))
            {
                return false;
            }
        }

        return true;
    }

    private bool IsValidPersonType(string value)
    {
        return IsAlphaNumeric(value);
    }
}
