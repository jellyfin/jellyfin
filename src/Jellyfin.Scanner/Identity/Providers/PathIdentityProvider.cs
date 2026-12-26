using System.Collections.Generic;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identity.Providers;

/// <summary>
/// What is in the same place is the same item.
/// </summary>
internal sealed class PathIdentityProvider : IItemIdentityProvider
{
    /// <inheritdoc />
    public string Name => "Path";

    /// <inheritdoc />
    public int Order => 0;

    /// <inheritdoc />
    public IEnumerable<IdentityKey> GetKeys(ItemIdentity item) => item.Path is null ? [] : [IdentityKey.FromPath(item.Path)];
}
