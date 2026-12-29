using System;
using MediaBrowser.Controller.Streaming;
using Microsoft.Extensions.Caching.Memory;

namespace Emby.Server.Implementations.Streaming;

/// <summary>
/// Memory cache of previously issued PlaybackInfo responses.
/// </summary>
public class StreamCacheManager : IStreamCacheManager
{
    private static readonly TimeSpan _expiration = TimeSpan.FromHours(48);

    private readonly IMemoryCache _memoryCache;

    /// <summary>
    /// Initializes a new instance of the <see cref="StreamCacheManager"/> class.
    /// </summary>
    /// <param name="memoryCache">Instance of the <see cref="IMemoryCache"/> interface.</param>
    public StreamCacheManager(IMemoryCache memoryCache)
    {
        _memoryCache = memoryCache;
    }

    /// <inheritdoc />
    public void Set(Guid streamId, StreamCacheData data)
        => _memoryCache.Set(new CacheKey(streamId), data, _expiration);

    /// <inheritdoc />
    public StreamCacheData? Get(Guid streamId)
        => _memoryCache.Get<StreamCacheData>(new CacheKey(streamId));

    /// <inheritdoc />
    public void Remove(Guid streamId)
        => _memoryCache.Remove(new CacheKey(streamId));

    // dedicated key keeps the entries from colliding with other users of the shared cache
    private readonly record struct CacheKey(Guid StreamId);
}
