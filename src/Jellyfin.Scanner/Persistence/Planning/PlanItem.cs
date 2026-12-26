using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Persistence.Planning;

/// <summary>
/// An item while its plan is worked out.
/// </summary>
internal sealed class PlanItem
{
    private Guid _id;

    /// <summary>
    /// Initializes a new instance of the <see cref="PlanItem"/> class.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="source">The result of Stage 3, if the item comes from there.</param>
    public PlanItem(BaseItem item, EnrichedItem? source = null)
    {
        Item = item;
        Source = source;
        OriginalId = item.Id;
        _id = item.Id;
    }

    /// <summary>
    /// Gets or sets the item to write.
    /// </summary>
    public BaseItem Item { get; set; }

    /// <summary>
    /// Gets or sets the result of Stage 3, if the item comes from there.
    /// </summary>
    public EnrichedItem? Source { get; set; }

    /// <summary>
    /// Gets the item as it is stored, or <c>null</c> if it is not. It is the same object as <see cref="Item"/> if the item
    /// does not come from Stage 3.
    /// </summary>
    public BaseItem? Stored { get; private set; }

    /// <summary>
    /// Gets the stored path.
    /// </summary>
    public string? StoredPath { get; private set; }

    /// <summary>
    /// Gets the ID of the stored parent.
    /// </summary>
    public Guid StoredParentId { get; private set; }

    /// <summary>
    /// Gets the IDs of the stored containers that the item is directly in. An episode in the folder of its series is in its
    /// season as well.
    /// </summary>
    public IReadOnlyList<Guid> StoredContainerIds { get; private set; } = [];

    /// <summary>
    /// Gets a value indicating whether the item was stored as a local version of another one, or as a part of it.
    /// </summary>
    public bool WasOwned { get; private set; }

    /// <summary>
    /// Gets the ID of the main video that the item was stored as a version of, if any.
    /// </summary>
    public Guid? StoredPrimaryId { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the item was stored as the main video of others.
    /// </summary>
    public bool HadVersions { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the file is somewhere else than what is stored says.
    /// </summary>
    public bool HasMoved => Stored is not null && !string.Equals(StoredPath, Item.Path, StringComparison.Ordinal);

    /// <summary>
    /// Gets the ID that the earlier stages gave the item, and by which other items refer to it.
    /// </summary>
    public Guid OriginalId { get; }

    /// <summary>
    /// Gets the ID the item will have.
    /// </summary>
    public Guid Id => MergedInto?.Id ?? _id;

    /// <summary>
    /// Gets or sets the item that this one is written as.
    /// </summary>
    public PlanItem? MergedInto { get; set; }

    /// <summary>
    /// Gets the item itself, or the one it is written as.
    /// </summary>
    public PlanItem Target => MergedInto?.Target ?? this;

    /// <summary>
    /// Gets the video that this one is a version or a part of.
    /// </summary>
    public PlanItem? Primary { get; init; }

    /// <summary>
    /// Gets a value indicating whether the item is an additional part. The ID of a part has to follow from its path, because
    /// the server works it out from there.
    /// </summary>
    public bool IsPart { get; init; }

    /// <summary>
    /// Gets or sets a value indicating whether an item that does not come from Stage 3 differs from what is stored.
    /// </summary>
    public bool IsChanged { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the item is not written, because it belongs to nothing.
    /// </summary>
    public bool IsDropped { get; set; }

    /// <summary>
    /// Gets a value indicating whether the result of Stage 3 is not used, because it was made from something that somebody else has
    /// changed since then.
    /// </summary>
    public bool IsOutdated { get; private set; }

    /// <summary>
    /// Gets a value indicating whether what the providers know the item by is not the same any more since Stage 3 loaded it.
    /// </summary>
    public bool IsReidentified { get; private set; }

    /// <summary>
    /// Gets a value indicating whether Stage 3 has to look at the item again, once it is stored.
    /// </summary>
    public bool NeedsRepeat { get; private set; }

    /// <summary>
    /// Gets or sets the item that takes over the playlist entries and user data of this one, which stays.
    /// </summary>
    public PlanItem? Replacement { get; set; }

    /// <summary>
    /// Gets the container, if the item is one.
    /// </summary>
    public ContainerInfo? Container => Source?.Source.Container;

    /// <summary>
    /// Gets a value indicating whether the item is written under its own ID.
    /// </summary>
    public bool IsWritten => !IsDropped && MergedInto is null;

    /// <summary>
    /// Gets a value indicating whether nothing stored has been found for the item.
    /// </summary>
    public bool IsNew => Stored is null && IsWritten;

    /// <summary>
    /// Creates the plan item for an item that is stored and that the scan did not look at.
    /// </summary>
    /// <param name="stored">The stored item.</param>
    /// <returns>The plan item.</returns>
    public static PlanItem FromStored(BaseItem stored)
    {
        var item = new PlanItem(stored);
        item.SetStored(stored);
        return item;
    }

    /// <summary>
    /// Gets the IDs of the containers that an item is directly in.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns>The IDs.</returns>
    public static IReadOnlyList<Guid> GetContainerIds(BaseItem item) => item is Episode episode ? [item.ParentId, episode.SeasonId] : [item.ParentId];

    /// <summary>
    /// Sets the stored item this one continues. It gets the ID of that item.
    /// </summary>
    /// <param name="stored">The stored item.</param>
    public void SetStored(BaseItem stored)
    {
        Stored = stored;
        StoredPath = stored.Path;
        StoredParentId = stored.ParentId;
        StoredContainerIds = GetContainerIds(stored);
        WasOwned = !stored.OwnerId.Equals(Guid.Empty);
        StoredPrimaryId = (stored as Video)?.PrimaryVersionId;
        HadVersions = stored is Video { LocalAlternateVersions.Length: > 0 };
        _id = stored.Id;
    }

    /// <summary>
    /// Leaves the item as it is stored if somebody else has saved it since Stage 3 loaded it. The result of Stage 3 does not have what
    /// they changed.
    /// </summary>
    /// <param name="stored">The item as it is stored now.</param>
    public void KeepNewerItem(BaseItem stored)
    {
        // A new item can turn out to be stored as well, but was never loaded.
        if (Source?.Source.ExistingItemId is { } id && id.Equals(stored.Id) && Item.DateLastSaved != stored.DateLastSaved)
        {
            IsReidentified = !string.Equals(Item.Name, stored.Name, StringComparison.Ordinal)
                || Item.ProviderIds.Count != stored.ProviderIds.Count
                || Item.ProviderIds.Any(p => !string.Equals(stored.ProviderIds.GetValueOrDefault(p.Key), p.Value, StringComparison.Ordinal));
            Item = stored;
            IsOutdated = true;
            NeedsRepeat = true;
        }
    }

    /// <summary>
    /// Has the item looked up again, because it lies in something that is not what Stage 3 took it for, such as another series.
    /// </summary>
    public void Repeat()
    {
        NeedsRepeat = true;
        if (Source?.Source.ExistingItemId is not null && Stored is not null)
        {
            Item = Stored;
            IsOutdated = true;
        }
        else
        {
            // As if a provider had failed, so that all of them are asked again.
            Item.DateLastRefreshed = default;
        }
    }

    /// <summary>
    /// Gives a new item another ID.
    /// </summary>
    /// <param name="id">The ID.</param>
    public void SetNewId(Guid id) => _id = id;

    /// <summary>
    /// Sets a value of the item and records whether that changed it.
    /// </summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="current">The current value.</param>
    /// <param name="value">The value it should have.</param>
    /// <param name="setValue">Sets the value.</param>
    public void Set<T>(T current, T value, Action<T> setValue)
    {
        if (!EqualityComparer<T>.Default.Equals(current, value))
        {
            setValue(value);
            IsChanged = true;
        }
    }
}
