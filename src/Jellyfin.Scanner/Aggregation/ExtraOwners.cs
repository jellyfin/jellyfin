using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Scanning;

namespace Jellyfin.Scanner.Aggregation;

/// <summary>
/// Gives extras the ID of their owner, whichever of the two is found first.
/// </summary>
internal sealed class ExtraOwners
{
    private readonly ConditionalWeakTable<FileScanScope, Links> _scans = new();

    /// <summary>
    /// Makes an item known as a possible owner.
    /// </summary>
    /// <param name="path">The path of the item.</param>
    /// <param name="itemId">The ID of the item.</param>
    /// <param name="scope">The scope of the scan.</param>
    public void AddOwner(string path, Guid itemId, FileScanScope scope) => _scans.GetOrCreateValue(scope).AddOwner(path, itemId);

    /// <summary>
    /// Sets the owner of an extra, now or as soon as it is known.
    /// </summary>
    /// <param name="extra">The extra.</param>
    /// <param name="ownerPath">The path of the owner.</param>
    /// <param name="scope">The scope of the scan.</param>
    public void SetOwner(BaseItem extra, string ownerPath, FileScanScope scope) => _scans.GetOrCreateValue(scope).SetOwner(extra, ownerPath);

    private sealed class Links
    {
        private readonly Lock _lock = new();
        private readonly Dictionary<string, Guid> _owners = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<BaseItem>> _waitingExtras = new(StringComparer.Ordinal);

        public void AddOwner(string path, Guid itemId)
        {
            lock (_lock)
            {
                _owners[path] = itemId;
                if (_waitingExtras.Remove(path, out var extras))
                {
                    extras.ForEach(e => e.OwnerId = itemId);
                }
            }
        }

        public void SetOwner(BaseItem extra, string ownerPath)
        {
            lock (_lock)
            {
                if (_owners.TryGetValue(ownerPath, out var ownerId))
                {
                    extra.OwnerId = ownerId;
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
