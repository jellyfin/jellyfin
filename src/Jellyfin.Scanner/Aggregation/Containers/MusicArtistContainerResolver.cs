using System.Collections.Generic;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Scanner.Aggregation.Containers;

/// <summary>
/// Resolves a music artist.
/// </summary>
internal sealed class MusicArtistContainerResolver : ContainerResolver<MusicArtist>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MusicArtistContainerResolver"/> class.
    /// </summary>
    /// <param name="existing">The finder for containers in the database.</param>
    /// <param name="metadata">The reader for metadata files.</param>
    /// <param name="initializer">The carrier initializer.</param>
    public MusicArtistContainerResolver(ExistingContainerFinder existing, ContainerMetadataReader metadata, CarrierInitializer initializer)
        : base(existing, metadata, initializer)
    {
    }

    /// <inheritdoc />
    public override ContainerKind Kind => ContainerKind.MusicArtist;

    /// <inheritdoc />
    protected override string MetadataFileName => "artist.nfo";

    /// <inheritdoc />
    protected override IReadOnlyCollection<string> IdentifyingProviders { get; } = [nameof(MetadataProvider.MusicBrainzArtist), nameof(MetadataProvider.AudioDbArtist)];
}
