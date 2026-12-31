using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Enrichment;

/// <summary>
/// Hands over what was loaded for many items at once, so that Stage 3 does not need queries for each of them. An entry is
/// released together with the identified item it is for.
/// </summary>
internal sealed class PreloadedItems
{
    private readonly ConditionalWeakTable<IdentifiedItem, PreloadedItem> _items = new();

    /// <summary>
    /// Adds what is stored about an item.
    /// </summary>
    /// <param name="source">The identified item.</param>
    /// <param name="stored">What is stored.</param>
    public void Add(IdentifiedItem source, PreloadedItem stored) => _items.AddOrUpdate(source, stored);

    /// <summary>
    /// Gets what is stored about an item.
    /// </summary>
    /// <param name="source">The identified item.</param>
    /// <param name="stored">What is stored.</param>
    /// <returns><c>true</c> if it was loaded.</returns>
    public bool TryGet(IdentifiedItem source, [NotNullWhen(true)] out PreloadedItem? stored) => _items.TryGetValue(source, out stored);
}
