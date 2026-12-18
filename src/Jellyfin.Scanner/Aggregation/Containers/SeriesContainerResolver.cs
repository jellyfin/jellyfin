using System;
using System.Collections.Generic;
using Emby.Naming.Common;
using Emby.Naming.TV;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Scanner.Aggregation.Containers;

/// <summary>
/// Resolves a series. It has no folder if its episodes lie loose in the library.
/// </summary>
internal sealed class SeriesContainerResolver : ContainerResolver<Series>
{
    private readonly NamingOptions _namingOptions;

    /// <summary>
    /// Initializes a new instance of the <see cref="SeriesContainerResolver"/> class.
    /// </summary>
    /// <param name="existing">The finder for containers in the database.</param>
    /// <param name="metadata">The reader for metadata files.</param>
    /// <param name="initializer">The carrier initializer.</param>
    /// <param name="namingOptions">The naming options.</param>
    public SeriesContainerResolver(
        ExistingContainerFinder existing,
        ContainerMetadataReader metadata,
        CarrierInitializer initializer,
        NamingOptions namingOptions)
        : base(existing, metadata, initializer)
    {
        _namingOptions = namingOptions;
    }

    /// <inheritdoc />
    public override ContainerKind Kind => ContainerKind.Series;

    /// <inheritdoc />
    protected override string MetadataFileName => "tvshow.nfo";

    /// <inheritdoc />
    protected override IReadOnlyCollection<string> IdentifyingProviders { get; } =
    [
        nameof(MetadataProvider.Tvdb),
        nameof(MetadataProvider.Tmdb),
        nameof(MetadataProvider.Imdb),
        nameof(MetadataProvider.TvMaze),
        "AniDB",
        "AniList",
        "AniSearch"
    ];

    /// <inheritdoc />
    protected override Series Create(
        ContainerKey key,
        IdentificationResult source,
        ContainerInfo? parent,
        ParsedMediaInfo hints,
        ScanContext context)
    {
        var item = base.Create(key, source, parent, hints, context);
        if (key.Path is not null)
        {
            item.ProductionYear ??= SeriesResolver.Resolve(_namingOptions, key.Path).Year;
        }

        return item;
    }

    /// <inheritdoc />
    protected override string GetName(ContainerKey key, IdentificationResult source, ScanContext context)
    {
        if (key.Path is not null)
        {
            return SeriesResolver.Resolve(_namingOptions, key.Path).Name is { Length: > 0 } name ? name : key.Name;
        }

        // The name in the key is in upper case.
        var seriesName = source.Best.Info.SeriesName?.Trim();
        return string.Equals(seriesName, key.Name, StringComparison.OrdinalIgnoreCase) ? seriesName! : key.Name;
    }
}
