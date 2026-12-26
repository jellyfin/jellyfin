using System.Collections.Generic;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// Says what identifies an item, so that the scanner can tell that something it found is something that is stored already.
/// </summary>
/// <remarks>
/// Two items are the same if they have the same type and a provider returns an equal key for both. The keys of different providers
/// are never compared with each other. A provider that knows nothing about an item returns no keys.
/// <para>
/// The scanner asks the providers in <see cref="IHasOrder.Order"/> order, and a match of an earlier one is preferred. The built-in
/// ones compare the path (0), the name and size of the file (100), the provider IDs (200), the title and size (300) and the date
/// and size (400). One that is only to be asked if those find nothing needs a higher order.
/// </para>
/// <para>
/// Not everything is known of every item. A stored folder, such as a series, is described without its name and size, so its keys
/// have to come from the path, the number or the provider IDs.
/// </para>
/// <para>
/// A provider is called for many items at the same time, so it must be thread safe. It must not access the database and should
/// not open files. If it fails, the error is logged and the item has no keys of this provider.
/// </para>
/// </remarks>
public interface IItemIdentityProvider : IHasOrder
{
    /// <summary>
    /// Gets the name of the provider, used in logs.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Gets the keys of an item. One equal key is enough for two items to be the same.
    /// </summary>
    /// <param name="item">What is known about the item.</param>
    /// <returns>The keys.</returns>
    IEnumerable<IdentityKey> GetKeys(ItemIdentity item);
}
