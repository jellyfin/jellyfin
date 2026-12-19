using System.Collections.Generic;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Scanner.Aggregation.Containers;

/// <summary>
/// Resolves a music album.
/// </summary>
internal sealed class MusicAlbumContainerResolver : ContainerResolver<MusicAlbum>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MusicAlbumContainerResolver"/> class.
    /// </summary>
    /// <param name="existing">The finder for containers in the database.</param>
    /// <param name="metadata">The reader for metadata files.</param>
    /// <param name="initializer">The carrier initializer.</param>
    public MusicAlbumContainerResolver(ExistingContainerFinder existing, ContainerMetadataReader metadata, CarrierInitializer initializer)
        : base(existing, metadata, initializer)
    {
    }

    /// <inheritdoc />
    public override ContainerKind Kind => ContainerKind.MusicAlbum;

    /// <inheritdoc />
    protected override string MetadataFileName => "album.nfo";

    /// <inheritdoc />
    protected override IReadOnlyCollection<string> IdentifyingProviders { get; } = [nameof(MetadataProvider.MusicBrainzAlbum), nameof(MetadataProvider.AudioDbAlbum)];
}
