using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Scanner.Identity;

/// <summary>
/// Finds items by what identifies them. Safe for use by several threads.
/// </summary>
/// <typeparam name="T">The type of the items.</typeparam>
internal sealed class IdentityIndex<T>
{
    private readonly Func<ItemIdentity, int, IReadOnlyCollection<IdentityKey>> _getKeys;
    private readonly int _providerCount;
    private readonly ILookup<Entry, IdentityMatch<T>> _items;

    /// <summary>
    /// Initializes a new instance of the <see cref="IdentityIndex{T}"/> class.
    /// </summary>
    /// <param name="items">The items.</param>
    /// <param name="describe">Tells what is known about an item.</param>
    /// <param name="providerCount">The number of providers.</param>
    /// <param name="getKeys">Gets the keys that a provider, given by its position, has for an item.</param>
    public IdentityIndex(IEnumerable<T> items, Func<T, ItemIdentity> describe, int providerCount, Func<ItemIdentity, int, IReadOnlyCollection<IdentityKey>> getKeys)
    {
        _providerCount = providerCount;
        _getKeys = getKeys;
        _items = items
            .Select(i => (Item: i, Identity: describe(i)))
            .SelectMany(i => Enumerable.Range(0, providerCount)
                .SelectMany(rank => GetEntries(i.Identity, rank))
                .Select(e => (Entry: e, Match: new IdentityMatch<T>(i.Item, e.Rank, IdentityKey.FromOptionalPath(i.Identity.Path)))))
            .OrderBy(i => i.Match)
            .ToLookup(i => i.Entry, i => i.Match);
    }

    /// <summary>
    /// Finds everything that is the same as an item. An item can be found by several providers.
    /// </summary>
    /// <param name="identity">What is known about the item.</param>
    /// <returns>The matches, the best one first.</returns>
    public IEnumerable<IdentityMatch<T>> Find(ItemIdentity identity) => Enumerable.Range(0, _providerCount).SelectMany(rank => Find(identity, rank));

    /// <summary>
    /// Finds what is the same as an item according to one provider.
    /// </summary>
    /// <param name="identity">What is known about the item.</param>
    /// <param name="rank">The position of the provider.</param>
    /// <returns>The matches, the best one first.</returns>
    public IEnumerable<IdentityMatch<T>> Find(ItemIdentity identity, int rank)
    {
        var entries = GetEntries(identity, rank).ToList();
        return entries.Count == 1 ? _items[entries[0]] : entries.SelectMany(e => _items[e]).Order();
    }

    private IEnumerable<Entry> GetEntries(ItemIdentity identity, int rank)
        => _getKeys(identity, rank).Select(k => new Entry(rank, identity.Type, identity.ExtraType, k));

    private readonly record struct Entry(int Rank, string Type, ExtraType? ExtraType, IdentityKey Key);
}
