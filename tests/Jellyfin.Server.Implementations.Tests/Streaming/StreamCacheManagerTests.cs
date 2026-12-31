using System;
using Emby.Server.Implementations.Streaming;
using MediaBrowser.Controller.Streaming;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Streaming;

public class StreamCacheManagerTests
{
    private readonly StreamCacheManager _manager = new(new MemoryCache(Options.Create(new MemoryCacheOptions())));

    [Fact]
    public void Get_AfterSet_ReturnsEntry()
    {
        var streamId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var playback = new PlaybackInfoResponse();
        var profile = new DeviceProfile();

        _manager.Set(streamId, new StreamCacheData(userId, playback, profile));

        var data = _manager.Get(streamId);

        Assert.NotNull(data);
        Assert.Equal(userId, data.UserId);
        Assert.Same(playback, data.PlaybackInfo);
        Assert.Same(profile, data.DeviceProfile);
    }

    [Fact]
    public void Get_Unknown_ReturnsNull()
        => Assert.Null(_manager.Get(Guid.NewGuid()));

    [Fact]
    public void Remove_Entry_RemovesIt()
    {
        var streamId = Guid.NewGuid();

        _manager.Set(streamId, new StreamCacheData(Guid.NewGuid(), new PlaybackInfoResponse(), new DeviceProfile()));
        _manager.Remove(streamId);

        Assert.Null(_manager.Get(streamId));
    }

    [Fact]
    public void Remove_Unknown_DoesNotThrow()
        => _manager.Remove(Guid.NewGuid());
}
