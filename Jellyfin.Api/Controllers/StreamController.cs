using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Api.Attributes;
using Jellyfin.Api.Constants;
using Jellyfin.Api.Extensions;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Streaming;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Net;
using MediaBrowser.Model.Session;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Api.Controllers;

/// <summary>
/// The stream controller.
/// </summary>
[Authorize]
public class StreamController : BaseJellyfinApiController
{
    private readonly IStreamCacheManager _streamCacheManager;
    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly IEnumerable<IStreamProvider> _streamProviders;

    /// <summary>
    /// Initializes a new instance of the <see cref="StreamController"/> class.
    /// </summary>
    /// <param name="streamCacheManager">Stream cache manager holding the cached playback info.</param>
    /// <param name="libraryManager">Library manager.</param>
    /// <param name="userManager">User manager.</param>
    /// <param name="streamProviders">All available stream providers.</param>
    public StreamController(IStreamCacheManager streamCacheManager, ILibraryManager libraryManager, IUserManager userManager, IEnumerable<IStreamProvider> streamProviders)
    {
        _streamCacheManager = streamCacheManager;
        _libraryManager = libraryManager;
        _userManager = userManager;
        _streamProviders = streamProviders;
    }

    /// <summary>
    /// Gets a progressive stream by selecting a compatible stream provider.
    /// </summary>
    /// <param name="streamId">The stream ID returned by a PlaybackInfo request.</param>
    /// <param name="sourceId">The ID of the media source in that PlaybackInfo response.</param>
    /// <response code="200">Stream returned.</response>
    /// <response code="400">No stream provider supports the selected output or the output is not progressive.</response>
    /// <response code="403">The stream belongs to another user.</response>
    /// <response code="404">The stream, media source, or item was not found.</response>
    /// <response code="501">This media type is not supported yet.</response>
    /// <returns>An <see cref="ActionResult"/>.</returns>
    [HttpGet("Progressive")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status501NotImplemented)]
    [ProducesMediaFile]
    public async Task<ActionResult> GetProgressiveStream([FromQuery, Required] Guid streamId, [FromQuery, Required] Guid sourceId)
    {
        if (_streamCacheManager.Get(streamId) is not (var userId, var playbackInfo, var deviceProfile))
        {
            return NotFound();
        }

        // only the original user or an administrator can use the stream
        if (!userId.Equals(User.GetUserId()) && !User.IsInRole(UserRoles.Administrator))
        {
            return Forbid();
        }

        var mediaSource = playbackInfo.MediaSources.FirstOrDefault(s => s.SourceId is { } id && id.Equals(sourceId));
        if (mediaSource is null)
        {
            return NotFound();
        }

        // empty GUID is from ApiKey usage
        var user = userId.Equals(Guid.Empty) ? null : _userManager.GetUserById(userId);
        if (user is null && !userId.Equals(Guid.Empty))
        {
            return NotFound();
        }

        var item = _libraryManager.GetItemById<BaseItem>(sourceId, user);
        if (item is null)
        {
            return NotFound();
        }

        if (item.MediaType != MediaType.Book)
        {
            // TODO migrate all progressive audio and video streams to this endpoint
            return StatusCode(StatusCodes.Status501NotImplemented);
        }

        if (mediaSource.TranscodingSubProtocol == MediaStreamProtocol.hls)
        {
            // this endpoint only returns progressive streams
            return StatusCode(StatusCodes.Status400BadRequest);
        }

        // resolve the output that playback info selected for this session
        var playMethod = mediaSource.SupportsDirectStream ? PlayMethod.DirectStream : PlayMethod.Transcode;
        var transcodingProfile = deviceProfile.TranscodingProfiles.FirstOrDefault(p => p.Context == EncodingContext.Streaming
            && p.Protocol == MediaStreamProtocol.http
            && string.Equals(p.Container, mediaSource.TranscodingContainer, StringComparison.OrdinalIgnoreCase));

        var provider = transcodingProfile is null ? null : _streamProviders.FirstOrDefault(p => p.Supports(item, transcodingProfile, playMethod));
        if (provider is null)
        {
            return StatusCode(StatusCodes.Status400BadRequest);
        }

        // name the download after the output container instead of the source file path
        var filename = item.Name + "." + mediaSource.TranscodingContainer;
        var stream = await provider.OpenStreamAsync(mediaSource, streamId, HttpContext.RequestAborted).ConfigureAwait(false);

        return File(stream, MimeTypes.GetMimeType(filename), filename);
    }
}
