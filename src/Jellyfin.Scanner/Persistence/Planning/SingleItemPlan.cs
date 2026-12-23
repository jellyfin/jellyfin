using System;
using System.Collections.Generic;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;

namespace Jellyfin.Scanner.Persistence.Planning;

/// <summary>
/// Plans the refresh of one stored item. It stays where it is, so there is nothing to compare it with.
/// </summary>
internal static class SingleItemPlan
{
    /// <summary>
    /// Creates the plan.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="enriched">What Stage 3 found, or <c>null</c> if that failed. Then only the item itself is stored, so that it keeps
    /// its people.</param>
    /// <param name="libraryId">The ID of the library.</param>
    /// <param name="libraryIds">The IDs of all libraries that the item is in.</param>
    /// <param name="options">The options of the library.</param>
    /// <param name="request">The request.</param>
    /// <returns>The plan.</returns>
    public static PersistencePlan Create(
        BaseItem item,
        EnrichedItem? enriched,
        Guid libraryId,
        IReadOnlyList<Guid> libraryIds,
        LibraryOptions options,
        ScanRequest request)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(request);

        var reason = (enriched?.UpdateType ?? ItemUpdateType.None) & ~ItemUpdateType.None;
        item.DateLastSaved = DateTime.UtcNow;
        PersistenceOperation[] operations =
        [
            new PersistenceOperation
            {
                Kind = PersistenceOperationKind.Update,
                ItemId = item.Id,
                Item = item,
                Source = enriched,
                ParentId = item.ParentId.Equals(Guid.Empty) ? null : item.ParentId,
                LibraryIds = libraryIds,
                UpdateReason = reason == 0 ? ItemUpdateType.MetadataImport : reason
            }
        ];
        return new PersistencePlan
        {
            LibraryId = libraryId,
            CorrelationId = request.CorrelationId,
            Operations = operations,
            FollowUpJobs = FollowUpJobs.Create(operations, options, request)
        };
    }
}
