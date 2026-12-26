using System.Collections.Generic;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Identification.Folders;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identification.Video;

/// <summary>
/// Recognises folders that exist only for the movie in them.
/// </summary>
internal sealed class VideoFolderRule : IFolderRule
{
    private readonly VideoFolderReader _videos;

    /// <summary>
    /// Initializes a new instance of the <see cref="VideoFolderRule"/> class.
    /// </summary>
    /// <param name="videos">The video folder reader.</param>
    public VideoFolderRule(VideoFolderReader videos)
    {
        _videos = videos;
    }

    /// <inheritdoc />
    public int Order => 50;

    /// <inheritdoc />
    public LibraryFolder? Classify(
        FolderListing folder,
        IReadOnlyList<LibraryFolder> parents,
        IReadOnlyList<string> metadataPaths,
        ScanContext context)
        => context.CollectionType is not (CollectionType.tvshows or CollectionType.photos)
            && VideoFolderReader.GetKind(context, parents) is { } kind
            && _videos.Read(folder.Path, kind, parents, context).SingleItem is not null
                ? new LibraryFolder(folder.Path, null)
                : null;
}
