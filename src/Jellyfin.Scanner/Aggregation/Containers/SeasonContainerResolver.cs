using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Emby.Naming.TV;
using Jellyfin.Scanner.Identification;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;

namespace Jellyfin.Scanner.Aggregation.Containers;

/// <summary>
/// Resolves a season. It has no folder if its episodes lie in the folder of the series.
/// </summary>
/// <remarks>
/// A season that is not found by its path is searched by its number below the series and not by provider IDs, because the
/// metadata file of a season often has the IDs of the series.
/// </remarks>
internal sealed class SeasonContainerResolver : ContainerResolver<Season>
{
    private readonly ILocalizationManager _localization;

    /// <summary>
    /// Initializes a new instance of the <see cref="SeasonContainerResolver"/> class.
    /// </summary>
    /// <param name="existing">The finder for containers in the database.</param>
    /// <param name="metadata">The reader for metadata files.</param>
    /// <param name="initializer">The carrier initializer.</param>
    /// <param name="localization">The localization manager.</param>
    public SeasonContainerResolver(
        ExistingContainerFinder existing,
        ContainerMetadataReader metadata,
        CarrierInitializer initializer,
        ILocalizationManager localization)
        : base(existing, metadata, initializer)
    {
        _localization = localization;
    }

    /// <inheritdoc />
    public override ContainerKind Kind => ContainerKind.Season;

    /// <inheritdoc />
    protected override string MetadataFileName => "season.nfo";

    /// <inheritdoc />
    protected override Season Create(
        ContainerKey key,
        IdentificationResult source,
        ContainerInfo? parent,
        ParsedMediaInfo hints,
        ScanContext context)
    {
        var item = base.Create(key, source, parent, hints, context);
        item.IndexNumber = GetNumber(key) ?? hints.IndexNumber;
        if (key.Path is not null)
        {
            // An IMDb ID can only be that of the series, because seasons have none.
            foreach (var (provider, id) in PathProviderIds.Read(key.Name).Where(i => i.Key != nameof(MetadataProvider.Imdb)))
            {
                item.TrySetProviderId(provider, id);
            }
        }

        return item;
    }

    /// <inheritdoc />
    protected override string GetName(ContainerKey key, IdentificationResult source, ScanContext context)
        => GetNumber(key) switch
        {
            null => key.Path is null ? _localization.GetServerLocalizedString("NameSeasonUnknown") : key.Name,
            0 => context.LibraryOptions.SeasonZeroDisplayName,
            var number => string.Format(CultureInfo.InvariantCulture, _localization.GetServerLocalizedString("NameSeasonNumber"), number)
        };

    /// <inheritdoc />
    protected override Season? FindExisting(ContainerKey key, Season item, ContainerInfo? parent, ScanContext context)
    {
        if (key.Path is not null && Existing.FindByPath(key.Path, typeof(Season), context) is Season season)
        {
            return season;
        }

        // Several folders without a number can be below the same series, so they cannot be told apart.
        return parent is { ExistingItemId: { } seriesId } && (item.IndexNumber is not null || key.Path is null)
            ? Existing.FindSeason(key, seriesId, item.IndexNumber, context) as Season
            : null;
    }

    /// <inheritdoc />
    protected override string GetIdKey(ContainerKey key, Season item, ContainerInfo? parent)
        => key.Path is null && parent is not null
            ? parent.Item.Id + (item.IndexNumber ?? -1).ToString(CultureInfo.InvariantCulture) + item.Name
            : base.GetIdKey(key, item, parent);

    /// <inheritdoc />
    protected override void SetRelations(Season item, ContainerInfo? parent)
    {
        if (parent?.Item is Series series)
        {
            item.SeriesId = series.Id;
            item.SeriesName = series.Name;
        }
    }

    private static int? GetNumber(ContainerKey key)
    {
        if (key.Path is null)
        {
            return int.TryParse(key.Name, CultureInfo.InvariantCulture, out var number) ? number : null;
        }

        return SeasonPathParser.Parse(key.Path, Path.GetDirectoryName(key.Path), true, true) is { IsSeasonFolder: true } season ? season.SeasonNumber : null;
    }
}
