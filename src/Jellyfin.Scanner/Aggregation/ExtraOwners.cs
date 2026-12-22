using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Aggregation;

/// <summary>
/// Links extras to their owner, whichever of the two is found first.
/// </summary>
/// <remarks>
/// Every item can be an owner, so the links of a library are released as soon as it is stored.
/// </remarks>
internal sealed class ExtraOwners
{
    private readonly ConditionalWeakTable<FileScanScope, ConcurrentDictionary<Guid, Links>> _scans = new();

    /// <summary>
    /// Makes an item known as a possible owner.
    /// </summary>
    /// <param name="path">The path of the item.</param>
    /// <param name="item">The item.</param>
    /// <param name="cachedItems">What the library manager has to have in its cache while extras of the item are enriched.</param>
    /// <param name="context">The scan context.</param>
    public void AddOwner(string path, BaseItem item, IReadOnlyList<BaseItem> cachedItems, ScanContext context)
        => GetLinks(context).AddOwner(path, item, cachedItems);

    /// <summary>
    /// Sets the owner of an extra, now or as soon as it is known.
    /// </summary>
    /// <param name="extra">The extra.</param>
    /// <param name="ownerPath">The path of the owner.</param>
    /// <param name="context">The scan context.</param>
    public void SetOwner(BaseItem extra, string ownerPath, ScanContext context) => GetLinks(context).SetOwner(extra, ownerPath);

    /// <summary>
    /// Gets what the library manager has to have in its cache while the extras of an owner are enriched, such as the owner
    /// itself if it is not stored yet.
    /// </summary>
    /// <param name="ownerPath">The path of the owner.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The items.</returns>
    public IReadOnlyList<BaseItem> GetCachedItems(string ownerPath, ScanContext context) => GetLinks(context).GetCachedItems(ownerPath);

    /// <summary>
    /// Releases the links of a library, because everything in it is stored.
    /// </summary>
    /// <param name="scope">The scope of the scan.</param>
    /// <param name="libraryId">The ID of the library.</param>
    public void Release(FileScanScope scope, Guid libraryId)
    {
        if (_scans.TryGetValue(scope, out var libraries))
        {
            libraries.TryRemove(libraryId, out _);
        }
    }

    private Links GetLinks(ScanContext context) => _scans.GetOrCreateValue(context.Scope).GetOrAdd(context.Root.LibraryId, _ => new Links());

    private sealed class Links
    {
        private readonly ConcurrentDictionary<string, Link> _links = new(StringComparer.Ordinal);

        public void AddOwner(string path, BaseItem item, IReadOnlyList<BaseItem> cachedItems)
        {
            var link = _links.AddOrUpdate(
                path,
                _ => new Link(item, cachedItems, []),
                (_, known) => known with { Owner = item, CachedItems = cachedItems });
            foreach (var extra in link.WaitingExtras)
            {
                extra.OwnerId = item.Id;
            }
        }

        public IReadOnlyList<BaseItem> GetCachedItems(string ownerPath)
            => _links.TryGetValue(ownerPath, out var link) ? link.CachedItems : [];

        public void SetOwner(BaseItem extra, string ownerPath)
        {
            // Either the owner is known by now, or it finds the extra here.
            var link = _links.AddOrUpdate(
                ownerPath,
                _ => new Link(null, [], [extra]),
                (_, known) => known.Owner is null ? known with { WaitingExtras = known.WaitingExtras.Add(extra) } : known);
            if (link.Owner is { } owner)
            {
                extra.OwnerId = owner.Id;
            }
        }

        private sealed record Link(BaseItem? Owner, IReadOnlyList<BaseItem> CachedItems, ImmutableList<BaseItem> WaitingExtras);
    }
}
