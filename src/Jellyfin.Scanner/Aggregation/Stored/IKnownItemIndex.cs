using System;
using System.Collections.Generic;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Aggregation.Stored;

/// <summary>
/// Tells where the items of a library are stored.
/// </summary>
internal interface IKnownItemIndex
{
    /// <summary>
    /// Gets everything in a library, and all folders of the server.
    /// </summary>
    /// <param name="libraryId">The ID of the library.</param>
    /// <returns>The items.</returns>
    IReadOnlyList<KnownItem> GetKnownItems(Guid libraryId);
}
