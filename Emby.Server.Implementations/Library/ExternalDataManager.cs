using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Controller.Trickplay;
using Microsoft.Extensions.Logging;

namespace Emby.Server.Implementations.Library;

/// <summary>
/// IExternalDataManager implementation.
/// </summary>
public class ExternalDataManager : IExternalDataManager
{
    private readonly IKeyframeManager _keyframeManager;
    private readonly IMediaSegmentManager _mediaSegmentManager;
    private readonly IPathManager _pathManager;
    private readonly ITrickplayManager _trickPlayManager;
    private readonly IChapterManager _chapterManager;
    private readonly ILogger<ExternalDataManager> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ExternalDataManager"/> class.
    /// </summary>
    /// <param name="keyframeManager">The keyframe manager.</param>
    /// <param name="mediaSegmentManager">The media segment manager.</param>
    /// <param name="pathManager">The path manager.</param>
    /// <param name="trickPlayManager">The trick play manager.</param>
    /// <param name="chapterManager">The chapter manager.</param>
    /// <param name="logger">The logger.</param>
    public ExternalDataManager(
        IKeyframeManager keyframeManager,
        IMediaSegmentManager mediaSegmentManager,
        IPathManager pathManager,
        ITrickplayManager trickPlayManager,
        IChapterManager chapterManager,
        ILogger<ExternalDataManager> logger)
    {
        _keyframeManager = keyframeManager;
        _mediaSegmentManager = mediaSegmentManager;
        _pathManager = pathManager;
        _trickPlayManager = trickPlayManager;
        _chapterManager = chapterManager;
        _logger = logger;
    }

    /// <inheritdoc/>
    public async Task DeleteExternalItemDataAsync(BaseItem item, CancellationToken cancellationToken)
    {
        DeleteExtractedData(item, includeMediaSideTrickplay: true);

        var itemId = item.Id;
        await _keyframeManager.DeleteKeyframeDataAsync(itemId, cancellationToken).ConfigureAwait(false);
        await _mediaSegmentManager.DeleteSegmentsAsync(itemId, cancellationToken).ConfigureAwait(false);
        await _trickPlayManager.DeleteTrickplayDataAsync(itemId, cancellationToken).ConfigureAwait(false);
        await _chapterManager.DeleteChapterDataAsync(itemId, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public void DeleteExternalItemFiles(BaseItem item)
    {
        DeleteExtractedData(item, includeMediaSideTrickplay: !MediaExists(item));
    }

    private static bool MediaExists(BaseItem item)
    {
        return File.Exists(item.Path) || Directory.Exists(item.Path);
    }

    private void DeleteExtractedData(BaseItem item, bool includeMediaSideTrickplay)
    {
        var mediaSideTrickplay = string.IsNullOrEmpty(item.Path) ? null : _pathManager.GetTrickplayDirectory(item, true);

        foreach (var path in _pathManager.GetExtractedDataPaths(item))
        {
            if (!includeMediaSideTrickplay && path == mediaSideTrickplay)
            {
                continue;
            }

            if (!Directory.Exists(path))
            {
                continue;
            }

            try
            {
                Directory.Delete(path, true);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Unable to prune external item data at {Path}: {Exception}", path, ex);
            }
        }
    }
}
