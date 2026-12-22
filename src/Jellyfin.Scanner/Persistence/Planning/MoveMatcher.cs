using System;
using System.Linq;
using Jellyfin.Scanner.Identity;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Persistence.Planning;

/// <summary>
/// Finds out which new files are files that are gone from another place. They keep their ID, and with it everything that
/// refers to them.
/// </summary>
internal sealed class MoveMatcher
{
    private readonly IItemIdentityService _identities;
    private readonly MovedItemUpdater _updater;

    /// <summary>
    /// Initializes a new instance of the <see cref="MoveMatcher"/> class.
    /// </summary>
    /// <param name="identities">Tells which items are the same.</param>
    /// <param name="updater">Combines a new item with the stored one.</param>
    public MoveMatcher(IItemIdentityService identities, MovedItemUpdater updater)
    {
        _identities = identities;
        _updater = updater;
    }

    /// <summary>
    /// Matches new files with removed ones, the most certain matches first.
    /// </summary>
    /// <param name="state">The state of the plan.</param>
    public void Match(PlanState state)
    {
        if (state.Removed.Count == 0)
        {
            return;
        }

        // A part is not a movie, and cannot become one without its ID changing.
        var matches = _identities.Match(
            state.Items.Where(i => i.IsNew && i.Container is null && !i.IsPart),
            i => ItemIdentity.FromItem(i.Item),
            state.Removed.Values.Where(i => !IsPart(i)),
            ItemIdentity.FromItem);
        foreach (var (item, stored) in matches)
        {
            state.SetStored(item, stored);
            _updater.Update(item);
        }
    }

    private static bool IsPart(BaseItem item) => item is Video { PrimaryVersionId: null, ExtraType: null } && !item.OwnerId.Equals(Guid.Empty);
}
