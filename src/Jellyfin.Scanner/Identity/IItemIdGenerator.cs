using System;
using MediaBrowser.Controller.Entities;

namespace Jellyfin.Scanner.Identity;

/// <summary>
/// The only place of the scanner that creates IDs of items. An ID says nothing about what an item is; see
/// <see cref="IItemIdentityService"/> for that.
/// </summary>
/// <remarks>
/// The rest of the server still works out some IDs itself, from a path or a name. Those have methods of their own here, and have to
/// stay as they are until the server looks these items up in another way. All others can be anything.
/// </remarks>
internal interface IItemIdGenerator
{
    /// <summary>
    /// Creates an ID that nothing else has.
    /// </summary>
    /// <returns>The ID.</returns>
    Guid Create();

    /// <summary>
    /// Creates the ID of a new item.
    /// </summary>
    /// <param name="key">What the ID can be derived from: the path, or something else that is unique if there is none.</param>
    /// <param name="type">The type of the item.</param>
    /// <param name="isUsed">Tells whether an item has an ID already.</param>
    /// <returns>An ID that is not used.</returns>
    Guid Create(string key, Type type, Func<Guid, bool> isUsed);

    /// <summary>
    /// Gets the ID of an additional part of a video, which the server derives from the path.
    /// </summary>
    /// <param name="path">The path of the part.</param>
    /// <returns>The ID.</returns>
    Guid GetPartId(string path);

    /// <summary>
    /// Gets the ID of the folder that a library consists of, which the server derives from the path.
    /// </summary>
    /// <param name="path">The path of the folder.</param>
    /// <returns>The ID.</returns>
    Guid GetLibraryFolderId(string path);

    /// <summary>
    /// Gets the ID of an item that only exists because others name it, such as a genre. The server derives it from the name.
    /// Different spellings can have the same ID.
    /// </summary>
    /// <typeparam name="T">The type of the item.</typeparam>
    /// <param name="name">The name.</param>
    /// <returns>The ID.</returns>
    Guid GetNameId<T>(string name)
        where T : BaseItem;
}
