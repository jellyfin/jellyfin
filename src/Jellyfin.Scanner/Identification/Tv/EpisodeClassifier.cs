using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Naming.TV;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Identification.Folders;
using Jellyfin.Scanner.Identification.Sidecars;
using Jellyfin.Scanner.Identification.Video;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identification.Tv;

/// <summary>
/// Identifies episodes.
/// </summary>
internal sealed class EpisodeClassifier : IFileClassificationProvider
{
    // For a file in a library without content type that only its name makes an episode.
    private const double NameOnlyConfidence = 0.7;

    private readonly VideoFolderReader _videos;
    private readonly FolderChainReader _folderChain;
    private readonly EpisodeNameParser _episodeNames;
    private readonly TvContainers _containers;
    private readonly SidecarHintReader _sidecars;

    /// <summary>
    /// Initializes a new instance of the <see cref="EpisodeClassifier"/> class.
    /// </summary>
    /// <param name="videos">The video folder reader.</param>
    /// <param name="folderChain">The folder chain reader.</param>
    /// <param name="episodeNames">The episode name parser.</param>
    /// <param name="containers">The container key builder.</param>
    /// <param name="sidecars">The sidecar reader.</param>
    public EpisodeClassifier(
        VideoFolderReader videos,
        FolderChainReader folderChain,
        EpisodeNameParser episodeNames,
        TvContainers containers,
        SidecarHintReader sidecars)
    {
        _videos = videos;
        _folderChain = folderChain;
        _episodeNames = episodeNames;
        _containers = containers;
        _sidecars = sidecars;
    }

    /// <inheritdoc />
    public string Name => "Episode";

    /// <inheritdoc />
    public int Order => 10;

    /// <inheritdoc />
    public bool CanClassify(ScannedFile file, ScanContext context)
        => context.CollectionType is null or CollectionType.tvshows && _videos.IsVideo(file);

    /// <inheritdoc />
    public ValueTask<IdentificationResult?> ClassifyAsync(ScannedFile file, ScanContext context, CancellationToken cancellationToken)
        => ValueTask.FromResult(Classify(file, context));

    private IdentificationResult? Classify(ScannedFile file, ScanContext context)
    {
        var folders = _folderChain.GetFolders(file, context);
        if (folders.AreInsideItem())
        {
            return IdentificationResult.NotAnItem(file);
        }

        var series = folders.FirstOrDefault(f => f.Kind == ContainerKind.Series);
        if (series is { IsGuess: true } && !_episodeNames.CanBeFolderOf(series.Path, _episodeNames.ParseStrictly(file.Path, file.IsDirectory)?.SeriesName))
        {
            // All its episodes are of one series, but only by chance, such as in "Downloads".
            folders = folders.Select(f => f == series ? new LibraryFolder(f.Path, ContainerKind.Folder) : f).ToList();
            series = null;
        }

        var isNameOnly = context.CollectionType is null && series is null or { IsGuess: true };
        if (isNameOnly && _episodeNames.ParseStrictly(file.Path, file.IsDirectory) is null)
        {
            return null;
        }

        if (_videos.Find(file, MediaKind.Episode, folders, context) is not { } video)
        {
            return _videos.IsSample(file, MediaKind.Episode, folders, context) ? IdentificationResult.Excluded(file) : IdentificationResult.NotAnItem(file);
        }

        var info = Parse(video.Item, folders);
        var seasonFolder = folders.FirstOrDefault(f => f.Kind == ContainerKind.Season);

        // Without a season folder the number decides which season the episode belongs to, so the NFO file has to be
        // considered here already.
        var seasonNumber = seasonFolder is null
            ? _sidecars.ReadNfo(file, video.Item.HasOwnFolder, context)?.Info.ParentIndexNumber ?? info?.SeasonNumber
            : info?.SeasonNumber ?? seasonFolder.Number;
        var seriesName = _episodeNames.GetSeriesName(series?.Path ?? info?.SeriesName);

        return new IdentificationResult
        {
            File = file,
            Candidates =
            [
                new IdentificationCandidate
                {
                    Kind = MediaKind.Episode,
                    Confidence = isNameOnly ? NameOnlyConfidence : 1,
                    Info = video.Item.ToInfo() with
                    {
                        Year = video.Item.Year ?? (info?.IsByDate == true ? info.Year : null),
                        PremiereDate = GetDate(info),
                        IndexNumber = info?.IsByDate == true ? null : info?.EpisodeNumber,
                        IndexNumberEnd = info?.IsByDate == true ? null : info?.EndingEpisodeNumber,
                        ParentIndexNumber = seasonNumber,
                        SeriesName = seriesName,
                        ProviderIds = PathProviderIds.Read(Path.GetFileNameWithoutExtension(file.Path))
                    },
                    Containers = _containers.Get(folders, seriesName, seasonNumber, context)
                }
            ]
        };
    }

    private static DateTime? GetDate(EpisodeInfo? info)
        => info is { IsByDate: true, Year: { } year, Month: { } month, Day: { } day }
            ? new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Utc)
            : null;

    private EpisodeInfo? Parse(VideoItem item, IReadOnlyList<LibraryFolder> folders)
    {
        var info = _episodeNames.Parse(item.Path, item.IsDirectory);

        // "Show S01E01/video.mkv"
        return info is null && folders is [.., { Kind: ContainerKind.Folder } folder] ? _episodeNames.Parse(folder.Path, true) : info;
    }
}
