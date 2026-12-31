using System;
using System.Collections.Generic;
using BaseItemDto = MediaBrowser.Controller.Entities.BaseItem;

namespace Jellyfin.Server.Implementations.Item;

/// <summary>
/// An item to save, with what its row takes from the items above it.
/// </summary>
/// <param name="Item">The item.</param>
/// <param name="AncestorIds">The IDs of everything it lies in, or <c>null</c> if its type has no ancestors.</param>
/// <param name="TopParentId">The ID of the library folder it lies in.</param>
/// <param name="InheritedTags">Its tags and those of everything it lies in.</param>
internal sealed record ItemRow(BaseItemDto Item, IReadOnlyList<Guid>? AncestorIds, Guid? TopParentId, IReadOnlyList<string> InheritedTags);
