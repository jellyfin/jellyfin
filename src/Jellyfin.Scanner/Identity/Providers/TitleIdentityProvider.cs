using System.Collections.Generic;
using System.Globalization;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identity.Providers;

/// <summary>
/// Recognises a file that was renamed but still says the same, such as another spelling of an episode number.
/// </summary>
internal sealed class TitleIdentityProvider : IItemIdentityProvider
{
    /// <inheritdoc />
    public string Name => "Title";

    /// <inheritdoc />
    public int Order => 300;

    /// <inheritdoc />
    public IEnumerable<IdentityKey> GetKeys(ItemIdentity item)
        => item is { Name: { } name, Size: { } size }
            ? [IdentityKey.Create("Title", IdentityKey.FromName(name).Value, ToString(size), ToString(item.ParentIndexNumber), ToString(item.IndexNumber))]
            : [];

    private static string? ToString(long? number) => number?.ToString(CultureInfo.InvariantCulture);
}
