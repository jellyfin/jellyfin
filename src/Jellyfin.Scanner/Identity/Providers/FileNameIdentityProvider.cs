using System.Collections.Generic;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identity.Providers;

/// <summary>
/// Recognises a file that is in another folder now.
/// </summary>
/// <remarks>
/// Without a size only the name is left, and names like "movie.mkv" or "Disc 1" are found in many folders. Such items need their
/// provider IDs to be recognised.
/// </remarks>
internal sealed class FileNameIdentityProvider : IItemIdentityProvider
{
    /// <inheritdoc />
    public string Name => "File name";

    /// <inheritdoc />
    public int Order => 100;

    /// <inheritdoc />
    public IEnumerable<IdentityKey> GetKeys(ItemIdentity item) => item is { Path: { } path, Size: { } size } ? [IdentityKey.FromFile(path, size)] : [];
}
