using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Scanning;

namespace Jellyfin.Scanner.Aggregation;

/// <summary>
/// Links extras to their owner, whichever of the two is found first.
/// </summary>
internal sealed class ExtraOwners
{
    private readonly ConditionalWeakTable<FileScanScope, Links> _scans = new();

    /// <summary>
    /// Makes an item known as a possible owner.
    /// </summary>
    /// <param name="path">The path of the item.</param>
    /// <param name="item">The item.</param>
    /// <param name="cachedItems">What the library manager has to have in its cache while extras of the item are enriched.</param>
    /// <param name="scope">The scope of the scan.</param>
    public void AddOwner(string path, BaseItem item, IReadOnlyList<BaseItem> cachedItems, FileScanScope scope)
        => _scans.GetOrCreateValue(scope).AddOwner(path, item, cachedItems);

    /// <summary>
    /// Sets the owner of an extra, now or as soon as it is known.
    /// </summary>
    /// <param name="extra">The extra.</param>
    /// <param name="ownerPath">The path of the owner.</param>
    /// <param name="scope">The scope of the scan.</param>
    public void SetOwner(BaseItem extra, string ownerPath, FileScanScope scope) => _scans.GetOrCreateValue(scope).SetOwner(extra, ownerPath);

    /// <summary>
    /// Gets what the library manager has to have in its cache while the extras of an owner are enriched, such as the owner
    /// itself if it is not stored yet.
    /// </summary>
    /// <param name="ownerPath">The path of the owner.</param>
    /// <param name="scope">The scope of the scan.</param>
    /// <returns>The items.</returns>
    public IReadOnlyList<BaseItem> GetCachedItems(string ownerPath, FileScanScope scope) => _scans.GetOrCreateValue(scope).GetCachedItems(ownerPath);

    private sealed class Links
    {
        private readonly Lock _lock = new();
        private readonly Dictionary<string, (BaseItem Item, IReadOnlyList<BaseItem> CachedItems)> _owners = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<BaseItem>> _waitingExtras = new(StringComparer.Ordinal);

        public void AddOwner(string path, BaseItem item, IReadOnlyList<BaseItem> cachedItems)
        {
            lock (_lock)
            {
                _owners[path] = (item, cachedItems);
                if (_waitingExtras.Remove(path, out var extras))
                {
                    extras.ForEach(e => e.OwnerId = item.Id);
                }
            }
        }

        public IReadOnlyList<BaseItem> GetCachedItems(string ownerPath)
        {
            lock (_lock)
            {
                return _owners.TryGetValue(ownerPath, out var owner) ? owner.CachedItems : [];
            }
        }

        public void SetOwner(BaseItem extra, string ownerPath)
        {
            lock (_lock)
            {
                if (_owners.TryGetValue(ownerPath, out var owner))
                {
                    extra.OwnerId = owner.Item.Id;
                }
                else if (_waitingExtras.TryGetValue(ownerPath, out var extras))
                {
                    extras.Add(extra);
                }
                else
                {
                    _waitingExtras[ownerPath] = [extra];
                }
            }
        }
    }
}
