using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Emby.Naming.TV;
using Jellyfin.Scanner.Identification.Folders;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identification.Tv;

/// <summary>
/// Builds the container keys of episodes.
/// </summary>
/// <remarks>
/// A series or season with a folder has the folder as its key. A season without one is named by its number below the
/// series, with an empty name if the number is unknown. A series without one is named by library and series name.
/// </remarks>
internal sealed class TvContainers
{
    private readonly FolderCache<Dictionary<string, string>> _seriesFolders = new();
    private readonly EpisodeNameParser _episodeNames;
    private readonly FolderReader _folders;

    /// <summary>
    /// Initializes a new instance of the <see cref="TvContainers"/> class.
    /// </summary>
    /// <param name="episodeNames">The episode name parser.</param>
    /// <param name="folders">The folder reader.</param>
    public TvContainers(EpisodeNameParser episodeNames, FolderReader folders)
    {
        _episodeNames = episodeNames;
        _folders = folders;
    }

    /// <summary>
    /// Gets the containers of an episode.
    /// </summary>
    /// <param name="folders">The folders the episode lies in.</param>
    /// <param name="seriesName">The series name, which is only used if the episode is not in a series folder.</param>
    /// <param name="seasonNumber">The season number, which is only used if the episode is not in a season folder.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The keys, outermost first.</returns>
    public IReadOnlyList<ContainerKey> Get(IReadOnlyList<LibraryFolder> folders, string? seriesName, int? seasonNumber, ScanContext context)
    {
        var containers = folders.GetContainers().ToList();
        if (folders.Any(f => f.Kind == ContainerKind.Season))
        {
            return containers;
        }

        var seriesPath = folders.FirstOrDefault(f => f.Kind == ContainerKind.Series)?.Path;
        var seriesIndex = containers.FindIndex(c => c.Kind == ContainerKind.Series);
        if (seriesIndex < 0)
        {
            if (string.IsNullOrWhiteSpace(seriesName))
            {
                return containers;
            }

            seriesPath = FindSeriesFolder(seriesName, context);
            seriesIndex = containers.Count;
            containers.Add(seriesPath is not null
                ? ContainerKey.FromPath(ContainerKind.Series, seriesPath)
                : ContainerKey.FromNames(ContainerKind.Series, context.Root.LibraryId.ToString("N", CultureInfo.InvariantCulture), seriesName));
        }

        containers.Insert(seriesIndex + 1, GetSeason(containers[seriesIndex], seriesPath, seasonNumber, context));
        return containers;
    }

    private ContainerKey GetSeason(ContainerKey series, string? seriesPath, int? number, ScanContext context)
    {
        var folder = seriesPath is null || number is null
            ? null
            : _folders.ReadNeighbour(seriesPath, context).Subfolders.FirstOrDefault(f =>
                SeasonPathParser.Parse(f.FullName, seriesPath, true, true) is { IsSeasonFolder: true } season && season.SeasonNumber == number);

        return folder is not null
            ? ContainerKey.FromPath(ContainerKind.Season, folder.FullName)
            : ContainerKey.FromParent(ContainerKind.Season, series, number?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
    }

    // Other episodes of the same series can lie in a proper series folder.
    private string? FindSeriesFolder(string seriesName, ScanContext context)
    {
        var folders = _seriesFolders.GetOrCreate(
            context,
            context.Root.Path,
            () =>
            {
                var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var folder in _folders.ReadNeighbour(context.Root.Path, context).Subfolders)
                {
                    if (_episodeNames.GetSeriesName(folder.FullName) is { } name
                        && _episodeNames.ParseStrictly(folder.FullName, true) is null)
                    {
                        result.TryAdd(name, folder.FullName);
                    }
                }

                return result;
            });

        return folders.GetValueOrDefault(seriesName);
    }
}
