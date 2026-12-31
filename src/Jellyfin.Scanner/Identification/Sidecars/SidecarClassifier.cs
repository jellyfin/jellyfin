using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Identification.Folders;
using Jellyfin.Scanner.Identification.Tv;
using Jellyfin.Scanner.Identification.Video;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identification.Sidecars;

/// <summary>
/// Adds what the NFO file of a video says about its identity.
/// </summary>
/// <remarks>
/// It runs after the classifiers that go by the path. Those have the last word on which files are items at all.
/// </remarks>
internal sealed class SidecarClassifier : IFileClassificationProvider
{
    // Where the library has no content type, the NFO file is the best source there is. Otherwise the content type is,
    // because the user chose it, and a different type in the NFO file only raises a doubt.
    private const double MixedLibraryConfidence = 0.95;
    private const double ContradictingConfidence = 0.5;

    private readonly SidecarHintReader _sidecars;
    private readonly VideoFolderReader _videos;
    private readonly FolderChainReader _folderChain;
    private readonly EpisodeNameParser _episodeNames;
    private readonly TvContainers _tvContainers;

    /// <summary>
    /// Initializes a new instance of the <see cref="SidecarClassifier"/> class.
    /// </summary>
    /// <param name="sidecars">The sidecar reader.</param>
    /// <param name="videos">The video folder reader.</param>
    /// <param name="folderChain">The folder chain reader.</param>
    /// <param name="episodeNames">The episode name parser.</param>
    /// <param name="tvContainers">The container key builder for episodes.</param>
    public SidecarClassifier(
        SidecarHintReader sidecars,
        VideoFolderReader videos,
        FolderChainReader folderChain,
        EpisodeNameParser episodeNames,
        TvContainers tvContainers)
    {
        _sidecars = sidecars;
        _videos = videos;
        _folderChain = folderChain;
        _episodeNames = episodeNames;
        _tvContainers = tvContainers;
    }

    /// <inheritdoc />
    public string Name => "Sidecar";

    /// <inheritdoc />
    public int Order => 100;

    /// <inheritdoc />
    public bool CanClassify(ScannedFile file, ScanContext context)
        => _videos.IsVideo(file)
            && VideoFolderReader.GetKind(context, []) is not null
            && file.SidecarPaths.Any(p => string.Equals(Path.GetExtension(p), ".nfo", StringComparison.OrdinalIgnoreCase));

    /// <inheritdoc />
    public ValueTask<IdentificationResult?> ClassifyAsync(ScannedFile file, ScanContext context, CancellationToken cancellationToken)
        => ValueTask.FromResult(Classify(file, context));

    private static MediaKind? GetKind(SidecarHints hints, MediaKind libraryKind, CollectionType? collectionType)
        => hints.RootElement switch
        {
            // The server itself writes this one for every video that is neither an episode nor a music video.
            "movie" => collectionType is CollectionType.homevideos or CollectionType.photos ? libraryKind : MediaKind.Movie,
            "episodedetails" => MediaKind.Episode,
            "musicvideo" => MediaKind.MusicVideo,
            null => libraryKind,

            // Such as the tvshow.nfo of a series that has its only episode named "tvshow".
            _ => null
        };

    private IdentificationResult? Classify(ScannedFile file, ScanContext context)
    {
        var folders = _folderChain.GetFolders(file, context);
        var libraryKind = VideoFolderReader.GetKind(context, folders)!.Value;
        if (_videos.Find(file, libraryKind, folders, context) is not { } video
            || _sidecars.ReadNfo(file, video.Item.HasOwnFolder || video.Item.IsAlone, context) is not { } hints
            || GetKind(hints, video.Kind, context.CollectionType) is not { } kind)
        {
            return null;
        }

        var info = kind == MediaKind.Episode ? hints.Info with { SeriesName = hints.Info.SeriesName ?? FindSeriesName(file, folders) } : hints.Info;
        var containers = kind == MediaKind.Episode
            ? _tvContainers.Get(folders, _episodeNames.GetSeriesName(info.SeriesName), info.ParentIndexNumber, context)
            : folders.GetContainersWithoutSeries();

        return new IdentificationResult
        {
            File = file,
            Candidates =
            [
                new IdentificationCandidate
                {
                    Kind = kind,
                    Confidence = GetConfidence(hints, context),
                    Info = info,
                    Containers = containers
                }
            ]
        };
    }

    // Only the folder is left to name the series, unless it is a series folder anyway or the name of the file tells.
    private string? FindSeriesName(ScannedFile file, IReadOnlyList<LibraryFolder> folders)
        => folders is [.., { } folder]
            && folders.All(f => f.Kind != ContainerKind.Series)
            && _episodeNames.ParseStrictly(file.Path, file.IsDirectory) is null
                ? _episodeNames.GetSeriesName(_episodeNames.ParseStrictly(folder.Path, true)?.SeriesName ?? folder.Path)
                : null;

    private static double GetConfidence(SidecarHints hints, ScanContext context)
        => context.CollectionType is null && hints.RootElement is not null ? MixedLibraryConfidence : ContradictingConfidence;
}
