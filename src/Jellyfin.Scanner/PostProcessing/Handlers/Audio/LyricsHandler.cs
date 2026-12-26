using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Lyrics;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Lyrics;
using AudioItem = MediaBrowser.Controller.Entities.Audio.Audio;

namespace Jellyfin.Scanner.PostProcessing.Handlers.Audio;

/// <summary>
/// Downloads the lyrics of a song that has none.
/// </summary>
internal sealed class LyricsHandler : ItemJobHandler<AudioItem>
{
    private readonly ILyricManager _lyricManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="LyricsHandler"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="lyricManager">The lyric manager.</param>
    public LyricsHandler(ILibraryManager libraryManager, IFileSystem fileSystem, ILyricManager lyricManager)
        : base(libraryManager, fileSystem)
    {
        _lyricManager = lyricManager;
    }

    /// <inheritdoc />
    public override string JobType => PostProcessingJobTypes.Lyrics;

    /// <inheritdoc />
    protected override bool IsWanted(AudioItem item, LibraryOptions options)
        => item is not AudioBook
            && _lyricManager.GetSupportedProviders(item).Any(p => !options.DisabledLyricFetchers.Contains(p.Name, StringComparer.OrdinalIgnoreCase));

    /// <inheritdoc />
    protected override async ValueTask<PostProcessingJobOutcome> HandleAsync(AudioItem item, LibraryOptions options, PostProcessingJob job, CancellationToken cancellationToken)
    {
        if (item.GetMediaStreams().Any(s => s.Type == MediaStreamType.Lyric))
        {
            return PostProcessingJobOutcome.Skipped;
        }

        var found = await _lyricManager.SearchLyricsAsync(
            new LyricSearchRequest
            {
                MediaPath = item.Path,
                SongName = item.Name,
                AlbumName = item.Album,
                AlbumArtistsNames = item.AlbumArtists,
                ArtistNames = item.Artists,
                Duration = item.RunTimeTicks,
                IsAutomated = true,
                DisabledLyricFetchers = options.DisabledLyricFetchers,
                LyricFetcherOrder = options.LyricFetcherOrder
            },
            cancellationToken).ConfigureAwait(false);
        if (found.Count > 0)
        {
            await _lyricManager.DownloadLyricsAsync(item, options, found[0].Id, cancellationToken).ConfigureAwait(false);
        }

        // There are no lyrics for many songs. The scheduled task asks again.
        return PostProcessingJobOutcome.Completed;
    }
}
