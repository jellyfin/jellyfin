using System;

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
    /// <param name="data">The PlaybackInfo response with the requesting user and device profile.</param>
    void Set(Guid streamId, StreamCacheData data);

    /// <summary>
    /// Attempts to retrieve a previously issued PlaybackInfo response.
    /// </summary>
    /// <param name="streamId">The stream ID of the response.</param>
    /// <returns>Returns the cached entry or <c>null</c> if not found.</returns>
    StreamCacheData? Get(Guid streamId);

    /// <summary>
    /// Removes a previously issued PlaybackInfo response.
    /// </summary>
    /// <param name="streamId">The stream ID of the response.</param>
    void Remove(Guid streamId);
}
