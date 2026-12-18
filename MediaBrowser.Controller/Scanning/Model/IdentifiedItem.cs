using System;
using System.Collections.Generic;
using MediaBrowser.Controller.Entities;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// The output of Stage 2.5: an identified file, or a container, joined with its resolved container chain
/// and a detached <see cref="BaseItem"/> carrier. This is the input of Stage 3.
/// </summary>
public sealed record IdentifiedItem
{
    /// <summary>
    /// Gets the detached carrier (<c>Movie</c>, <c>Episode</c>, <c>Series</c>, …). Parent references are set in memory only.
    /// </summary>
    public required BaseItem Item { get; init; }

    /// <summary>
    /// Gets the identification this item came from. <c>null</c> for containers and for items loaded from the database (metadata-only scans).
    /// </summary>
    public IdentificationResult? Identification { get; init; }

    /// <summary>
    /// Gets the candidate that was chosen. For an ambiguous result this is the best candidate until Stage 3 decides.
    /// </summary>
    public IdentificationCandidate? Candidate { get; init; }

    /// <summary>
    /// Gets the resolved containers this item belongs to, outermost first.
    /// </summary>
    public IReadOnlyList<ContainerInfo> Containers { get; init; } = [];

    /// <summary>
    /// Gets the container this item represents, when the item is itself a container.
    /// </summary>
    public ContainerInfo? Container { get; init; }

    /// <summary>
    /// Gets the ID of the existing database item, or <c>null</c> when it is new.
    /// </summary>
    public Guid? ExistingItemId { get; init; }

    /// <summary>
    /// Gets the scanned file, or <c>null</c> for containers and database-loaded items.
    /// </summary>
    public ScannedFile? File => Identification?.File;

    /// <summary>
    /// Gets a value indicating whether this item represents a container.
    /// </summary>
    public bool IsContainer => Container is not null;
}
