using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Aggregation.Containers;

/// <summary>
/// Resolves a plain folder.
/// </summary>
internal sealed class FolderContainerResolver : ContainerResolver<Folder>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="FolderContainerResolver"/> class.
    /// </summary>
    /// <param name="existing">The finder for containers in the database.</param>
    /// <param name="metadata">The reader for metadata files.</param>
    /// <param name="initializer">The carrier initializer.</param>
    public FolderContainerResolver(ExistingContainerFinder existing, ContainerMetadataReader metadata, CarrierInitializer initializer)
        : base(existing, metadata, initializer)
    {
    }

    /// <inheritdoc />
    public override ContainerKind Kind => ContainerKind.Folder;
}
