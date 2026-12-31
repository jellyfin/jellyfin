using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.Providers.MediaInfo;

/// <summary>
/// Makes images from the media streams of a file.
/// </summary>
public interface IStreamImageProvider : IDynamicImageProvider
{
    /// <summary>
    /// Gets an image of a file whose streams are not stored yet.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="type">The type of the image.</param>
    /// <param name="streams">The media streams of the file.</param>
    /// <param name="attachments">The attachments of the file.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The image.</returns>
    Task<DynamicImageResponse> GetImage(
        BaseItem item,
        ImageType type,
        IReadOnlyList<MediaStream> streams,
        IReadOnlyList<MediaAttachment> attachments,
        CancellationToken cancellationToken);
}
