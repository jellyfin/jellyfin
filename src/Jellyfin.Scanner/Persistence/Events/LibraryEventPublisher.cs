using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Persistence.Events;

/// <summary>
/// Tells the rest of the server what a committed plan changed.
/// </summary>
internal sealed class LibraryEventPublisher
{
    private readonly ILibraryManager _libraryManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryEventPublisher"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager, which has the events.</param>
    public LibraryEventPublisher(ILibraryManager libraryManager)
    {
        _libraryManager = libraryManager;
    }

    /// <summary>
    /// Updates the items the library manager keeps in memory, and raises the events: first added items, then updated and
    /// moved ones, then deleted ones.
    /// </summary>
    /// <param name="plan">The plan. It has to be committed.</param>
    /// <param name="reroutedIds">The IDs of the playlists and collections that link to a replacement now.</param>
    public void Publish(PersistencePlan plan, IReadOnlyList<Guid> reroutedIds)
    {
        var saves = plan.Operations.Where(o => o.Kind != PersistenceOperationKind.Delete).ToList();
        var deletes = plan.Operations.Where(o => o.Kind == PersistenceOperationKind.Delete).ToList();
        foreach (var operation in saves)
        {
            // Enrichment set what it found so far. From now on it is read from the database.
            Forget(operation.Item);
            _libraryManager.RegisterItem(operation.Item!);
        }

        foreach (var operation in deletes)
        {
            _libraryManager.UnregisterItem(operation.ItemId);
        }

        // Only the database has their new links and user data. Saving one with its old links would lose the replacements. And Stage 3 can
        // have registered the older state of a container that somebody else has saved.
        foreach (var id in reroutedIds.Concat(plan.UserDataHeirs.Select(h => h.ItemId)).Concat(plan.OutdatedItems))
        {
            _libraryManager.UnregisterItem(id);
        }

        // Before the first event, so that every listener sees the library as it is now.
        var deletedIds = deletes.Select(o => o.ItemId).ToHashSet();
        var parents = plan.Operations
            .SelectMany(o => new[] { o.ParentId ?? Guid.Empty, o.Item!.OwnerId })
            .Where(id => !id.Equals(Guid.Empty) && !deletedIds.Contains(id))
            .Distinct()
            .Select(_libraryManager.GetItemById)
            .OfType<BaseItem>()
            .ToDictionary(i => i.Id);
        foreach (var parent in parents.Values)
        {
            Forget(parent);
        }

        foreach (var operation in saves.Where(o => o.Kind == PersistenceOperationKind.Insert))
        {
            _libraryManager.ReportItemAdded(operation.Item!, GetParent(operation));
        }

        foreach (var operation in saves.Where(o => o.Kind != PersistenceOperationKind.Insert))
        {
            _libraryManager.ReportItemUpdated(operation.Item!, GetParent(operation), operation.UpdateReason);
        }

        var deletedItems = deletes.DistinctBy(o => o.ItemId).ToDictionary(o => o.ItemId, o => o.Item!);
        foreach (var operation in deletes)
        {
            _libraryManager.ReportItemRemoved(operation.Item!, GetParent(operation) ?? deletedItems.GetValueOrDefault(operation.ParentId ?? Guid.Empty));
        }

        BaseItem? GetParent(PersistenceOperation operation) => parents.GetValueOrDefault(operation.ParentId ?? Guid.Empty);
    }

    private static void Forget(BaseItem? item)
    {
        if (item is Folder folder)
        {
            folder.Children = null;
            folder.UserData = null;
        }
    }
}
