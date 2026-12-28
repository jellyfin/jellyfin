using System;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.MediaInfo;

namespace MediaBrowser.Controller.Streaming;

/// <summary>
/// Defines a cache of issued PlaybackInfo responses keyed by their stream ID.
/// </summary>
public interface IStreamCacheManager
{
    /// <summary>
    /// Caches a PlaybackInfo response.
    /// </summary>
    /// <param name="streamId">The stream ID of the response.</param>
    /// <param name="userId">The ID of the user who requested the PlaybackInfo or <see cref="Guid.Empty"/> when there is none.</param>
    /// <param name="playbackInfo">The PlaybackInfo response.</param>
    /// <param name="deviceProfile">The device profile of the request.</param>
    void Set(Guid streamId, Guid userId, PlaybackInfoResponse playbackInfo, DeviceProfile deviceProfile);

    /// <summary>
    /// Attempts to retrieve a previously issued PlaybackInfo response.
    /// </summary>
    /// <param name="streamId">The stream ID of the response.</param>
    /// <returns>Returns the ID of the user who requested it, the PlaybackInfo response, and the device profile, or <c>null</c> if not found.</returns>
    (Guid UserId, PlaybackInfoResponse PlaybackInfo, DeviceProfile DeviceProfile)? Get(Guid streamId);

    /// <summary>
    /// Removes a previously issued PlaybackInfo response.
    /// </summary>
    /// <param name="streamId">The stream ID of the response.</param>
    void Remove(Guid streamId);
}
