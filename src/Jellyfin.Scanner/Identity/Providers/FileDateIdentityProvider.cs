using System.Collections.Generic;
using System.Globalization;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identity.Providers;

/// <summary>
/// Recognises a file by its date, which does not change when the file is renamed.
/// </summary>
internal sealed class FileDateIdentityProvider : IItemIdentityProvider
{
    /// <inheritdoc />
    public string Name => "File date";

    /// <inheritdoc />
    public int Order => 400;

    /// <inheritdoc />
    public IEnumerable<IdentityKey> GetKeys(ItemIdentity item)
        => item is { DateModifiedUtc: { } date, Size: { } size }
            ? [IdentityKey.Create("FileDate", date.Ticks.ToString(CultureInfo.InvariantCulture), size.ToString(CultureInfo.InvariantCulture))]
            : [];
}
