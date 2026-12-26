using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Identity;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Scanner.Enrichment.People;

/// <summary>
/// The people that the library has, and those that were found earlier in the scan. Everybody is looked up once per scan.
/// </summary>
internal sealed class KnownPeople
{
    private readonly ILibraryManager _libraryManager;
    private readonly IItemIdGenerator _ids;
    private readonly ConcurrentDictionary<IdentityKey, KnownPerson?> _byName = new();
    private readonly ConcurrentDictionary<IdentityKey, KnownPerson> _byProviderId = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="KnownPeople"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager. Only used to read.</param>
    /// <param name="ids">Knows the IDs that the server gives to names.</param>
    public KnownPeople(ILibraryManager libraryManager, IItemIdGenerator ids)
    {
        _libraryManager = libraryManager;
        _ids = ids;
    }

    /// <summary>
    /// Replaces people with those that are known already: the ones with the same name, or else with the same provider ID.
    /// </summary>
    /// <param name="people">The people.</param>
    /// <returns>The people, each credit once.</returns>
    public IReadOnlyList<PersonInfo> Match(IReadOnlyList<PersonInfo> people)
    {
        var named = people.Where(p => !string.IsNullOrWhiteSpace(p.Name)).ToList();
        FindByNames(named);
        FindByProviderIds(named.Where(p => _byName[IdentityKey.FromName(p.Name)] is null));

        var result = new List<PersonInfo>(named.Count);
        foreach (var person in named)
        {
            // Two spellings of a name can turn out to be the same person.
            PeopleHelper.AddPerson(result, Apply(Find(person), person));
        }

        return result;
    }

    private static PersonInfo Apply(KnownPerson known, PersonInfo person)
    {
        var providerIds = new Dictionary<string, string>(known.ProviderIds, StringComparer.OrdinalIgnoreCase);
        foreach (var (provider, id) in person.ProviderIds)
        {
            providerIds[provider] = id;
        }

        // A copy, because providers can keep what they return.
        return new PersonInfo
        {
            ItemId = person.ItemId,
            Name = known.Name,
            Role = person.Role,
            Type = person.Type,
            SortOrder = person.SortOrder,
            ImageUrl = person.ImageUrl,
            ProviderIds = providerIds
        };
    }

    // The merger only drops unknown IDs for some providers.
    private static IEnumerable<KeyValuePair<string, string>> GetIds(IEnumerable<KeyValuePair<string, string>> providerIds)
        => providerIds.Where(i => ItemIdentity.IsKnownId(i.Value));

    private static IdentityKey GetKey(KeyValuePair<string, string> providerId) => IdentityKey.FromProviderId(providerId.Key, providerId.Value);

    private KnownPerson Find(PersonInfo person)
    {
        var name = IdentityKey.FromName(person.Name);
        var known = _byName[name]
            ?? GetIds(person.ProviderIds).Select(i => _byProviderId.GetValueOrDefault(GetKey(i))).FirstOrDefault(p => p is not null)
            ?? new KnownPerson(person.Name.Trim(), new Dictionary<string, string>());

        // Somebody else can have added the name in the meantime.
        known = _byName.AddOrUpdate(name, known, (_, current) => current ?? known)!;
        Remember(known, person.ProviderIds);
        return known;
    }

    // The server finds a person by the ID that follows from the name.
    private void FindByNames(IEnumerable<PersonInfo> people)
    {
        var ids = people
            .DistinctBy(p => IdentityKey.FromName(p.Name))
            .Where(p => !_byName.ContainsKey(IdentityKey.FromName(p.Name)))
            .ToDictionary(p => IdentityKey.FromName(p.Name), p => (Id: _ids.GetNameId<Person>(p.Name.Trim()), Name: p.Name.Trim()));
        if (ids.Count == 0)
        {
            return;
        }

        var query = new InternalItemsQuery { ItemIds = ids.Values.Select(i => i.Id).Distinct().ToArray(), DtoOptions = new DtoOptions(true) };
        var stored = _libraryManager.GetItemList(query).OfType<Person>().DistinctBy(p => p.Id).ToDictionary(p => p.Id);
        foreach (var (key, (id, name)) in ids)
        {
            _byName.TryAdd(key, stored.TryGetValue(id, out var person) ? Remember(person, name) : null);
        }
    }

    private void FindByProviderIds(IEnumerable<PersonInfo> people)
    {
        var ids = people
            .SelectMany(p => GetIds(p.ProviderIds))
            .Where(i => !_byProviderId.ContainsKey(GetKey(i)))
            .GroupBy(i => i.Key, i => i.Value, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), StringComparer.OrdinalIgnoreCase);
        if (ids.Count == 0)
        {
            return;
        }

        var query = new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.Person],
            HasAnyProviderIds = ids,
            DtoOptions = new DtoOptions(true)
        };
        foreach (var person in _libraryManager.GetItemList(query))
        {
            // The server names the folder after the name that it knew first.
            Remember(person, Path.GetFileName(person.Path));
        }
    }

    // If somebody has renamed the person, the new name does not lead to them. It would be somebody new, or even another person.
    private KnownPerson? Remember(BaseItem person, string? firstName)
    {
        var name = new[] { person.Name, firstName }.FirstOrDefault(n => !string.IsNullOrWhiteSpace(n) && _ids.GetNameId<Person>(n).Equals(person.Id));
        if (name is null)
        {
            return null;
        }

        var known = new KnownPerson(name, new Dictionary<string, string>(person.ProviderIds, StringComparer.OrdinalIgnoreCase));
        Remember(known, known.ProviderIds);
        return known;
    }

    private void Remember(KnownPerson person, IEnumerable<KeyValuePair<string, string>> providerIds)
    {
        foreach (var id in GetIds(providerIds))
        {
            _byProviderId.TryAdd(GetKey(id), person);
        }
    }
}
