using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Session;

namespace MediaBrowser.Controller.Streaming;

/// <summary>
/// Defines a provider that can open a media stream.
/// </summary>
public interface IStreamProvider
{
    /// <summary>
    /// Returns whether this provider can convert the source item to the requested output.
    /// </summary>
    /// <param name="item">The source media item to evaluate.</param>
    /// <param name="profile">The transcoding profile describing the requested output.</param>
    /// <param name="playMethod">Either <see cref="PlayMethod.DirectStream"/> for a container change or <see cref="PlayMethod.Transcode"/> when the content is encoded again.</param>
    /// <returns>Returns <c>true</c> if supported.</returns>
    bool Supports(BaseItem item, TranscodingProfile profile, PlayMethod playMethod);

    /// <summary>
    /// Opens a stream for the requested media source.
    /// </summary>
    /// <param name="mediaSource">The negotiated media source.</param>
    /// <param name="streamId">The stream ID.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Returns an open stream.</returns>
    ValueTask<Stream> OpenStreamAsync(MediaSourceInfo mediaSource, Guid streamId, CancellationToken cancellationToken);
}
