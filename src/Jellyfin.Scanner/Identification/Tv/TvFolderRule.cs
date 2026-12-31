using System;
using System.Collections.Generic;
using System.Linq;
using Emby.Naming.Common;
using Emby.Naming.TV;
using Emby.Naming.Video;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Identification.Folders;
using Jellyfin.Scanner.Identification.Sidecars;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identification.Tv;

/// <summary>
/// Recognises series and season folders.
/// </summary>
internal sealed class TvFolderRule : IFolderRule
{
    private readonly NamingOptions _namingOptions;
    private readonly EpisodeNameParser _episodeNames;
    private readonly SidecarHintReader _sidecars;
    private readonly FolderReader _folders;

    /// <summary>
    /// Initializes a new instance of the <see cref="TvFolderRule"/> class.
    /// </summary>
    /// <param name="namingOptions">The naming options.</param>
    /// <param name="episodeNames">The episode name parser.</param>
    /// <param name="sidecars">The sidecar reader.</param>
    /// <param name="folders">The folder reader.</param>
    public TvFolderRule(NamingOptions namingOptions, EpisodeNameParser episodeNames, SidecarHintReader sidecars, FolderReader folders)
    {
        _namingOptions = namingOptions;
        _episodeNames = episodeNames;
        _sidecars = sidecars;
        _folders = folders;
    }

    /// <inheritdoc />
    public int Order => 10;

    /// <inheritdoc />
    public LibraryFolder? Classify(
        FolderListing folder,
        IReadOnlyList<LibraryFolder> parents,
        IReadOnlyList<string> metadataPaths,
        ScanContext context)
    {
        if (context.CollectionType is not (null or CollectionType.tvshows))
        {
            return null;
        }

        if (parents.Any(p => p.Kind == ContainerKind.Series))
        {
            return parents[^1].Kind == ContainerKind.Series
                ? ClassifyInSeries(folder, parents[^1], metadataPaths, context)
                : new LibraryFolder(folder.Path, ContainerKind.Folder);
        }

        if (context.CollectionType == CollectionType.tvshows
            || metadataPaths.FindMetadata("tvshow.nfo") is not null
            || folder.Subfolders.Any(f => SeasonPathParser.Parse(f.FullName, folder.Path, false, false).SeasonNumber.HasValue)
            || HoldsOnlyFoldersWithSeasonMetadata(folder, context))
        {
            return new LibraryFolder(folder.Path, ContainerKind.Series);
        }

        return HoldsOnlyEpisodesOfOneSeries(folder)
            ? new LibraryFolder(folder.Path, ContainerKind.Series) { IsGuess = true }
            : null;
    }

    /// <summary>
    /// Checks whether a folder that is named like a series is one, for an episode that lies somewhere else. Without a content type, it can
    /// just as well be that of a movie.
    /// </summary>
    /// <param name="path">The path of a folder directly in the library.</param>
    /// <param name="context">The scan context.</param>
    /// <returns><c>true</c> if it has episodes in it. There can also be something else next to them.</returns>
    public bool HoldsEpisodes(string path, ScanContext context)
    {
        if (context.CollectionType == CollectionType.tvshows)
        {
            return true;
        }

        var folder = _folders.ReadNeighbour(path, context);
        return Classify(folder, [], folder.Files.Select(f => f.FullName).ToList(), context) is { Kind: ContainerKind.Series }
            || GetEpisodes(folder).Any(e => e is not null)
            || folder.Subfolders.Any(f => _episodeNames.ParseStrictly(f.FullName, true) is not null)
            || folder.Files.Any(f => string.Equals(f.Extension, ".nfo", StringComparison.OrdinalIgnoreCase) && _sidecars.Read(f.FullName, context)?.RootElement == "episodedetails");
    }

    // A single file of this kind must not turn a folder of movies or series into a series. The first of those ends the search, so
    // it does not have to look through thousands of them.
    private bool HoldsOnlyFoldersWithSeasonMetadata(FolderListing folder, ScanContext context)
    {
        // Next to the seasons of a series can only be more of its episodes.
        if (GetEpisodes(folder).Any(e => e is null || !_episodeNames.CanBeFolderOf(folder.Path, e.SeriesName)))
        {
            return false;
        }

        var isFound = false;
        foreach (var subfolder in folder.Subfolders.Where(f => !_namingOptions.AllExtrasTypesFolderNames.ContainsKey(f.Name)))
        {
            var content = _folders.ReadNeighbour(subfolder.FullName, context);
            if (content.HasFile("season.nfo"))
            {
                if (IsFolderOfAnotherSeries(content))
                {
                    return false;
                }

                isFound = true;
            }
            else if (content.HasFile("tvshow.nfo")
                || content.Subfolders.Count > 0
                || content.Files.Any(f => VideoResolver.IsVideoFile(f.FullName, _namingOptions)))
            {
                return false;
            }
        }

        return isFound;

        // A series with a single season can have its episodes and the file for the season directly in its folder.
        bool IsFolderOfAnotherSeries(FolderListing subfolder)
            => subfolder.HasFile("tvshow.nfo")
                || GetEpisodes(subfolder).Any(e => e is not null
                    && !_episodeNames.CanBeFolderOf(folder.Path, e.SeriesName)
                    && _episodeNames.CanBeFolderOf(subfolder.Path, e.SeriesName));
    }

    private LibraryFolder ClassifyInSeries(FolderListing folder, LibraryFolder series, IReadOnlyList<string> metadataPaths, ScanContext context)
    {
        var season = SeasonPathParser.Parse(folder.Path, series.Path, true, true);
        var number = season.IsSeasonFolder ? season.SeasonNumber : null;
        if (number is null && metadataPaths.FindMetadata("season.nfo") is { } metadataPath)
        {
            number = _sidecars.Read(metadataPath, context)?.Info.IndexNumber;
        }

        // A folder per episode is not a season.
        return number is null && _episodeNames.Parse(folder.Path, true) is { EpisodeNumber: not null, SeasonNumber: not null }
            ? new LibraryFolder(folder.Path, ContainerKind.Folder)
            : new LibraryFolder(folder.Path, ContainerKind.Season) { Number = number };
    }

    private bool HoldsOnlyEpisodesOfOneSeries(FolderListing folder)
    {
        // "Firefly S01E01" is a download folder of a single episode, not the folder of a series.
        if (_episodeNames.ParseStrictly(folder.Path, true) is not null)
        {
            return false;
        }

        var episodes = GetEpisodes(folder).ToList();
        return episodes.Count > 0
            && episodes.All(e => e is not null)
            && _episodeNames.GroupBySeries(episodes, e => e!.SeriesName).Count == 1;
    }

    // What the names of the videos in a folder say, without extras. Null for a video that is not named like an episode.
    private IEnumerable<EpisodeInfo?> GetEpisodes(FolderListing folder)
        => folder.Files
            .Where(f => VideoResolver.IsVideoFile(f.FullName, _namingOptions)
                && ExtraRuleResolver.GetExtraInfo(f.FullName, _namingOptions, folder.Path).ExtraType is null)
            .Select(f => _episodeNames.ParseStrictly(f.FullName, false));
}
