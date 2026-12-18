using System.Collections.Generic;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// The output of Stage 3: a detached carrier with merged metadata plus everything that is stored next to it.
/// Nothing here has been written to the database.
/// </summary>
/// <remarks>
/// The scalar fields that a <c>MetadataResult&lt;T&gt;</c> carries are merged into <see cref="Item"/>.
/// The lists a <c>MetadataResult&lt;T&gt;</c> keeps outside the item (people, images) are kept here, next to the
/// data that Stage 4 writes to separate tables (streams, chapters, attachments).
/// </remarks>
public sealed record EnrichedItem
{
    /// <summary>
    /// Gets the Stage 2.5 item this was built from.
    /// </summary>
    public required IdentifiedItem Source { get; init; }

    /// <summary>
    /// Gets the carrier with merged metadata. Usually the same instance as <see cref="IdentifiedItem.Item"/>.
    /// </summary>
    public required BaseItem Item { get; init; }

    /// <summary>
    /// Gets the people credited on the item.
    /// </summary>
    public IReadOnlyList<PersonInfo> People { get; init; } = [];

    /// <summary>
    /// Gets the images of the item (local, dynamic and downloaded).
    /// </summary>
    public IReadOnlyList<ItemImageInfo> Images { get; init; } = [];

    /// <summary>
    /// Gets the media streams found by probing, or an empty list when the file was not probed.
    /// </summary>
    public IReadOnlyList<MediaStream> MediaStreams { get; init; } = [];

    /// <summary>
    /// Gets the chapters found by probing (metadata only, no images).
    /// </summary>
    public IReadOnlyList<ChapterInfo> Chapters { get; init; } = [];

    /// <summary>
    /// Gets the attachments found by probing.
    /// </summary>
    public IReadOnlyList<MediaAttachment> Attachments { get; init; } = [];

    /// <summary>
    /// Gets a value indicating whether the file was probed in this scan. When <c>false</c>, Stage 4 keeps the stored streams, chapters and attachments.
    /// </summary>
    public bool WasProbed { get; init; }

    /// <summary>
    /// Gets a value indicating whether any metadata field changed compared to the stored item.
    /// </summary>
    public bool MetadataChanged { get; init; }

    /// <summary>
    /// Gets a value indicating whether the image set changed compared to the stored item.
    /// </summary>
    public bool ImagesChanged { get; init; }

    /// <summary>
    /// Gets a value indicating whether the item could not be identified with enough confidence.
    /// It is persisted with basic data and offered for manual identification.
    /// </summary>
    public bool IsUnidentified { get; init; }
}
