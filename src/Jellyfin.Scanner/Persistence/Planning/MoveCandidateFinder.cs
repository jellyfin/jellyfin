using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Scanner.Identity;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Persistence.Planning;

/// <summary>
/// Finds out which of the files that are gone can be new ones that could not be planned, so that they are not deleted.
/// </summary>
internal sealed class MoveCandidateFinder
{
    private readonly StoredItems _storedItems;
    private readonly VersionPlanner _versions;
    private readonly IItemIdentityService _identities;

    /// <summary>
    /// Initializes a new instance of the <see cref="MoveCandidateFinder"/> class.
    /// </summary>
    /// <param name="storedItems">Reads stored items.</param>
    /// <param name="versions">Knows the versions of the videos.</param>
    /// <param name="identities">Tells which items are the same.</param>
    public MoveCandidateFinder(StoredItems storedItems, VersionPlanner versions, IItemIdentityService identities)
    {
        _storedItems = storedItems;
        _versions = versions;
        _identities = identities;
    }

    /// <summary>
    /// Finds the files.
    /// </summary>
    /// <param name="input">What could not be planned.</param>
    /// <param name="removedFiles">The files that are gone.</param>
    /// <returns>The IDs of the items whose files can be somewhere else now.</returns>
    public IReadOnlyCollection<Guid> Find(PersistenceInput input, IReadOnlyList<ScannedFile> removedFiles)
    {
        var removedIds = removedFiles.Select(f => f.KnownItemId!.Value).ToList();
        if (removedIds.Count == 0)
        {
            return [];
        }

        try
        {
            // Any version can be a new one.
            var state = new PlanState(input);
            _versions.AddItems(state);
            var newItems = state.Items.Where(i => i.Container is null && !i.IsPart && i.Source?.Source.ExistingItemId is null).Select(i => i.Item);
            var index = _identities.CreateIndex(newItems, ItemIdentity.FromItem);
            return _storedItems.GetByIds(removedIds).Values.Where(s => index.Find(ItemIdentity.FromItem(s)).Any()).Select(s => s.Id).ToList();
        }
#pragma warning disable CA1031 // If that cannot be found out either, each of them can be one.
        catch (Exception)
#pragma warning restore CA1031
        {
            return removedIds;
        }
    }
}
