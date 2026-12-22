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
    /// Gets all folders of the server.
    /// </summary>
    /// <param name="libraryId">The ID of the library that is scanned. The result tells which folders are in it.</param>
    /// <returns>The folders.</returns>
    IReadOnlyList<KnownItem> GetFolders(Guid libraryId);

    /// <summary>
    /// Gets what is in a library, without the folders.
    /// </summary>
    /// <param name="libraryId">The ID of the library.</param>
    /// <param name="scope">Limits the items to a folder, or <c>null</c> to get all of them. A few from elsewhere can still be there.</param>
    /// <returns>The items.</returns>
    IReadOnlyList<KnownItem> GetFiles(Guid libraryId, FolderScope? scope);

    /// <summary>
    /// Gets the extras, parts and versions of items, wherever they are.
    /// </summary>
    /// <param name="ownerIds">The IDs of the items.</param>
    /// <returns>What belongs to them.</returns>
    IReadOnlyList<KnownItem> GetOwned(IReadOnlyCollection<Guid> ownerIds);
}
