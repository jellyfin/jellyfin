using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Identity;

/// <summary>
/// Compares items by the keys that the providers have for them.
/// </summary>
internal sealed class ItemIdentityService : IItemIdentityService
{
    private readonly IReadOnlyList<IItemIdentityProvider> _providers;
    private readonly ILogger<ItemIdentityService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ItemIdentityService"/> class.
    /// </summary>
    /// <param name="providers">The providers.</param>
    /// <param name="logger">The logger.</param>
    public ItemIdentityService(IEnumerable<IItemIdentityProvider> providers, ILogger<ItemIdentityService> logger)
    {
        _providers = providers.OrderBy(p => p.Order).ToList();
        _logger = logger;
    }

    /// <inheritdoc />
    public IdentityIndex<T> CreateIndex<T>(IEnumerable<T> items, Func<T, ItemIdentity> describe) => new(items, describe, _providers.Count, GetKeys);

    /// <inheritdoc />
    public IReadOnlyList<(TFound Found, TStored Stored)> Match<TFound, TStored>(
        IEnumerable<TFound> found,
        Func<TFound, ItemIdentity> describeFound,
        IEnumerable<TStored> stored,
        Func<TStored, ItemIdentity> describeStored)
    {
        // By their position, because equal ones can still be different items.
        var storedItems = stored.ToList();
        var index = CreateIndex(Enumerable.Range(0, storedItems.Count), i => describeStored(storedItems[i]));
        var remaining = Enumerable.Range(0, storedItems.Count).ToHashSet();
        var open = found.Select(i => (Item: i, Identity: describeFound(i))).ToList();

        var result = new List<(TFound Found, TStored Stored)>();
        for (var rank = 0; rank < _providers.Count && remaining.Count > 0; rank++)
        {
            var unmatched = new List<(TFound Item, ItemIdentity Identity)>();
            foreach (var item in open)
            {
                if (index.Find(item.Identity, rank).FirstOrDefault(m => remaining.Contains(m.Item)) is { } match)
                {
                    remaining.Remove(match.Item);
                    result.Add((item.Item, storedItems[match.Item]));
                }
                else
                {
                    unmatched.Add(item);
                }
            }

            open = unmatched;
        }

        return result;
    }

    /// <inheritdoc />
    public bool IsSame(ItemIdentity a, ItemIdentity b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);

        return CreateIndex([b], i => i).Find(a).Any();
    }

    /// <inheritdoc />
    public bool IsSameChild(ItemIdentity a, ItemIdentity b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);

        // Seasons do not have to have a folder.
        return string.Equals(a.Type, b.Type, StringComparison.Ordinal)
            && (a.Type == typeof(Season).FullName
                ? a.IndexNumber is not null && a.IndexNumber == b.IndexNumber
                : GetFolderName(a) is { } name && name == GetFolderName(b));
    }

    private static IdentityKey? GetFolderName(ItemIdentity item) => IdentityKey.FromOptionalPath(Path.GetFileName(item.Path));

    private IReadOnlyCollection<IdentityKey> GetKeys(ItemIdentity item, int rank)
    {
        var provider = _providers[rank];
        try
        {
            return provider.GetKeys(item).Distinct().ToList();
        }
#pragma warning disable CA1031 // A plugin must not stop the scan.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogError(ex, "Error in {Provider} identifying {Path}, going on without it", provider.Name, item.Path ?? item.Name);
            return [];
        }
    }
}
