using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Identification.Folders;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identification.Video;

/// <summary>
/// Identifies movies, music videos and home videos.
/// </summary>
internal sealed class VideoClassifier : IFileClassificationProvider
{
    // Without a content type, a video is called a movie because nothing says otherwise. Any hint is better than that.
    private const double MixedLibraryConfidence = 0.5;

    private readonly VideoFolderReader _videos;
    private readonly FolderChainReader _folderChain;

    /// <summary>
    /// Initializes a new instance of the <see cref="VideoClassifier"/> class.
    /// </summary>
    /// <param name="videos">The video folder reader.</param>
    /// <param name="folderChain">The folder chain reader.</param>
    public VideoClassifier(VideoFolderReader videos, FolderChainReader folderChain)
    {
        _videos = videos;
        _folderChain = folderChain;
    }

    /// <inheritdoc />
    public string Name => "Video";

    /// <inheritdoc />
    public int Order => 20;

    /// <inheritdoc />
    public bool CanClassify(ScannedFile file, ScanContext context)
        => context.CollectionType != CollectionType.tvshows
            && VideoFolderReader.GetKind(context, []) is not null
            && _videos.IsVideo(file);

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

        if (folders.Any(f => f is { Kind: ContainerKind.Series, IsGuess: false }))
        {
            return null;
        }

        // If the series is only a guess, the file can still be a movie with an unlucky name. The folder must then not be
        // read as one of movies, because similar names would be taken for versions of the same movie.
        var isInGuessedSeries = folders.Any(f => f.Kind == ContainerKind.Series);
        var kind = isInGuessedSeries ? MediaKind.Episode : VideoFolderReader.GetKind(context, folders)!.Value;
        if (_videos.Find(file, kind, folders, context) is not { } video)
        {
            return _videos.IsSample(file, kind, folders, context) ? IdentificationResult.Excluded(file) : IdentificationResult.NotAnItem(file);
        }

        return new IdentificationResult
        {
            File = file,
            Candidates =
            [
                new IdentificationCandidate
                {
                    Kind = isInGuessedSeries ? MediaKind.Movie : video.Kind,
                    Confidence = context.CollectionType is null ? MixedLibraryConfidence : 1,
                    Info = video.Item.ToInfo() with { ProviderIds = ReadProviderIds(video.Item, video.Kind, context) },
                    Containers = folders.GetContainersWithoutSeries()
                }
            ]
        };
    }

    private static IReadOnlyDictionary<string, string> ReadProviderIds(VideoItem item, MediaKind kind, ScanContext context)
    {
        if (kind == MediaKind.Video)
        {
            return ParsedMediaInfo.Empty.ProviderIds;
        }

        var fileName = Path.GetFileName(item.Path);
        var folderPath = Path.GetDirectoryName(item.Path)!;

        // The name of a folder with several videos says nothing about a single one of them.
        return (item.HasOwnFolder || item.IsAlone) && !item.IsDirectory && !FolderReader.IsRoot(folderPath, context)
            ? PathProviderIds.Read(Path.GetFileName(folderPath), fileName)
            : PathProviderIds.Read(fileName);
    }
}
