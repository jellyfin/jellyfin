using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identity.Providers;

/// <summary>
/// Recognises another file of the same movie, or another folder of the same series.
/// </summary>
internal sealed class ProviderIdIdentityProvider : IItemIdentityProvider
{
    /// <inheritdoc />
    public string Name => "Provider IDs";

    /// <summary>
    /// Gets the order. The same file is a better match than another one of the same movie.
    /// </summary>
    public int Order => 200;

    /// <inheritdoc />
    public IEnumerable<IdentityKey> GetKeys(ItemIdentity item) => item.ProviderIds.Select(p => IdentityKey.FromProviderId(item, p.Key, p.Value));
}
