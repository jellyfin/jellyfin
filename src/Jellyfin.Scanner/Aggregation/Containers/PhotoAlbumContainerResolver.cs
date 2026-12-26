using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Aggregation.Containers;

/// <summary>
/// Resolves a photo album.
/// </summary>
internal sealed class PhotoAlbumContainerResolver : ContainerResolver<PhotoAlbum>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PhotoAlbumContainerResolver"/> class.
    /// </summary>
    /// <param name="existing">The finder for containers in the database.</param>
    /// <param name="metadata">The reader for metadata files.</param>
    /// <param name="initializer">The carrier initializer.</param>
    public PhotoAlbumContainerResolver(ExistingContainerFinder existing, ContainerMetadataReader metadata, CarrierInitializer initializer)
        : base(existing, metadata, initializer)
    {
    }

    /// <inheritdoc />
    public override ContainerKind Kind => ContainerKind.PhotoAlbum;
}
