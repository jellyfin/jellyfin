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
    /// Gets how often the folders were read.
    /// </summary>
    public int Reads { get; private set; }

    /// <summary>
    /// Gets the folders whose files were read, or <c>null</c> for the whole library.
    /// </summary>
    public List<FolderScope?> Scopes { get; } = [];

    public IReadOnlyList<KnownItem> GetFolders(Guid libraryId)
    {
        Reads++;
        return getItems().Where(i => i.IsFolder).Select(Describe).ToList();
    }

    public IReadOnlyList<KnownItem> GetFiles(Guid libraryId, FolderScope? scope)
    {
        Scopes.Add(scope);
        return getItems().Where(i => !i.IsFolder && (scope is null || i.Path?.StartsWith(scope.Path, StringComparison.Ordinal) == true)).Select(Describe).ToList();
    }

    public IReadOnlyList<KnownItem> GetOwned(IReadOnlyCollection<Guid> ownerIds)
        => getItems().Where(i => ownerIds.Contains(i.OwnerId)).Select(Describe).ToList();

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
