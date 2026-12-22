using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Extensions;
using Jellyfin.Scanner.Aggregation.Stored;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Tests.Aggregation;

/// <summary>
/// Describes where items are, the way the database does.
/// </summary>
/// <param name="getItems">Gets the items.</param>
internal sealed class InMemoryKnownItems(Func<IEnumerable<BaseItem>> getItems) : IKnownItemIndex
{
    /// <summary>
    /// Gets how often the items were read.
    /// </summary>
    public int Reads { get; private set; }

    public IReadOnlyList<KnownItem> GetKnownItems(Guid libraryId)
    {
        Reads++;
        return getItems().Select(Describe).ToList();
    }

    private static KnownItem Describe(BaseItem item)
        => new(item.Id, item.GetType().FullName!, string.IsNullOrEmpty(item.Path) ? null : item.Path, item.ParentId)
        {
            OwnerId = item.OwnerId,
            SeasonId = item is Episode episode ? episode.SeasonId : Guid.Empty,
            IsVirtualItem = item.IsVirtualItem,
            IsFolder = item.IsFolder,
            IsInLibrary = true,
            DateCreated = item.DateCreated,
            DateLastRefreshedUtc = item.DateLastRefreshed == default ? null : item.DateLastRefreshed,
            IsLocked = item.IsLocked,
            IndexNumber = item.IndexNumber,
            CleanName = item.IsFolder ? item.Name?.GetCleanValue() : null,
            ProviderIds = item.IsFolder ? item.ProviderIds.ToList() : []
        };
}
