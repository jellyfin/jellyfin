using System.Collections.Generic;
using Jellyfin.Scanner.FileScan;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Scanner.Aggregation.Containers;

/// <summary>
/// Resolves a box set that is defined by a folder.
/// </summary>
internal sealed class BoxSetContainerResolver : ContainerResolver<BoxSet>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="BoxSetContainerResolver"/> class.
    /// </summary>
    /// <param name="existing">The finder for containers in the database.</param>
    /// <param name="metadata">The reader for metadata files.</param>
    /// <param name="initializer">The carrier initializer.</param>
    public BoxSetContainerResolver(ExistingContainerFinder existing, ContainerMetadataReader metadata, CarrierInitializer initializer)
        : base(existing, metadata, initializer)
    {
    }

    /// <inheritdoc />
    public override ContainerKind Kind => ContainerKind.BoxSet;

    /// <inheritdoc />
    protected override string MetadataFileName => BoxSetFolder.MetadataFileName;

    /// <inheritdoc />
    protected override IReadOnlyCollection<string> IdentifyingProviders { get; } = [nameof(MetadataProvider.Tmdb)];

    /// <inheritdoc />
    protected override string GetName(ContainerKey key, IdentificationResult source, ScanContext context)
        => BoxSetFolder.GetName(key.Name);
}
