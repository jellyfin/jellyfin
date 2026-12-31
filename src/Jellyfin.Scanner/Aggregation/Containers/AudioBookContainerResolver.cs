using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Aggregation.Containers;

/// <summary>
/// Resolves the folder of an audiobook with several files.
/// </summary>
/// <remarks>
/// The item type for audiobooks stands for a file, so the folder that keeps the chapters together is a plain one.
/// </remarks>
internal sealed class AudioBookContainerResolver : ContainerResolver<Folder>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AudioBookContainerResolver"/> class.
    /// </summary>
    /// <param name="existing">The finder for containers in the database.</param>
    /// <param name="metadata">The reader for metadata files.</param>
    /// <param name="initializer">The carrier initializer.</param>
    public AudioBookContainerResolver(ExistingContainerFinder existing, ContainerMetadataReader metadata, CarrierInitializer initializer)
        : base(existing, metadata, initializer)
    {
    }

    /// <inheritdoc />
    public override ContainerKind Kind => ContainerKind.AudioBook;
}
