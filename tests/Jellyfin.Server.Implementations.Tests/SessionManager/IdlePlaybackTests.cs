using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Devices;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Events;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.SessionManager;

[Collection("LibraryManagerTests")]
public sealed class IdlePlaybackTests : IDisposable
{
    private const long HalfwayPositionTicks = 30 * TimeSpan.TicksPerMinute;

    private readonly ILibraryManager? _previousLibraryManager;

    public IdlePlaybackTests()
    {
        _previousLibraryManager = BaseItem.LibraryManager;

        // Resolves the (empty) alternate versions of the episode when the stop propagates its played state
        BaseItem.LibraryManager = Mock.Of<ILibraryManager>();
    }

    public void Dispose()
    {
        BaseItem.LibraryManager = _previousLibraryManager!;
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(123456789L, 123456789L)]
    public async Task CheckForIdlePlayback_StopsAtLastClientReportedPosition(long? clientPositionTicks, long? expectedPositionTicks)
    {
        var playbackStopped = new TaskCompletionSource<long?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var eventManager = new Mock<IEventManager>();
        eventManager
            .Setup(manager => manager.PublishAsync(It.IsAny<PlaybackStopEventArgs>()))
            .Callback<PlaybackStopEventArgs>(eventArgs => playbackStopped.TrySetResult(eventArgs.PlaybackPositionTicks))
            .Returns(Task.CompletedTask);
        await using var sessionManager = new Emby.Server.Implementations.Session.SessionManager(
            NullLogger<Emby.Server.Implementations.Session.SessionManager>.Instance,
            eventManager.Object,
            Mock.Of<IUserDataManager>(),
            Mock.Of<IServerConfigurationManager>(),
            Mock.Of<ILibraryManager>(),
            Mock.Of<IUserManager>(),
            Mock.Of<IMusicManager>(),
            Mock.Of<IDtoService>(),
            Mock.Of<IImageProcessor>(),
            Mock.Of<IServerApplicationHost>(),
            Mock.Of<IDeviceManager>(),
            Mock.Of<IMediaSourceManager>(),
            Mock.Of<IHostApplicationLifetime>());
        var session = await sessionManager.LogSessionActivity(
            "Test Client",
            "1.0.0",
            "test-device",
            "Test Device",
            "127.0.0.1",
            null);
        session.NowPlayingItem = new BaseItemDto
        {
            Id = Guid.NewGuid(),
            Name = "Test Item"
        };
        session.PlayState.PositionTicks = 987654321;

        if (clientPositionTicks.HasValue)
        {
            session.StartAutomaticProgress(new PlaybackProgressInfo
            {
                IsPaused = true,
                PositionTicks = clientPositionTicks
            });
            session.StopAutomaticProgress();
        }

        var idlePlaybackCallback = typeof(Emby.Server.Implementations.Session.SessionManager)
            .GetMethod("CheckForIdlePlayback", BindingFlags.Instance | BindingFlags.NonPublic)!;
        idlePlaybackCallback.Invoke(sessionManager, new object?[] { null });

        var stoppedPositionTicks = await playbackStopped.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(expectedPositionTicks, stoppedPositionTicks);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CheckForIdlePlayback_SkipsUserDataChangedAfterCheckIn(bool markedPlayedAfterCheckIn)
    {
        var checkIn = DateTime.UtcNow.AddMinutes(-10);
        var user = new User("test", "default", "default");
        var episode = new Episode { Id = Guid.NewGuid(), RunTimeTicks = 60 * TimeSpan.TicksPerMinute };
        var data = new UserItemData { Key = "episode", PlayCount = 1 };
        var userDataManager = CreateUserDataManager(data);
        var playbackStopped = new TaskCompletionSource<PlaybackStopEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var eventManager = CreateEventManager(playbackStopped);
        await using var sessionManager = CreateSessionManager(userDataManager.Object, eventManager.Object, user, episode);
        var session = await sessionManager.LogSessionActivity("Test Client", "1.0.0", "test-device", "Test Device", "127.0.0.1", user);
        await sessionManager.OnPlaybackProgress(new PlaybackProgressInfo
        {
            SessionId = session.Id,
            ItemId = episode.Id,
            Item = new BaseItemDto { Id = episode.Id, Name = "Test Episode" },
            MediaSourceId = episode.Id.ToString("N"),
            PositionTicks = HalfwayPositionTicks
        });

        session.LastPlaybackCheckIn = checkIn;
        data.LastPlayedDate = checkIn;

        if (markedPlayedAfterCheckIn)
        {
            data.Played = true;
            data.PlaybackPositionTicks = 0;
            data.LastPlayedDate = DateTime.UtcNow;
        }

        var idlePlaybackCallback = typeof(Emby.Server.Implementations.Session.SessionManager)
            .GetMethod("CheckForIdlePlayback", BindingFlags.Instance | BindingFlags.NonPublic)!;
        idlePlaybackCallback.Invoke(sessionManager, new object?[] { null });

        var eventArgs = await playbackStopped.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(episode.Id, eventArgs.Item?.Id);
        Assert.Equal(HalfwayPositionTicks, eventArgs.PlaybackPositionTicks);
        if (markedPlayedAfterCheckIn)
        {
            Assert.True(data.Played);
            Assert.Equal(0L, data.PlaybackPositionTicks);
            userDataManager.Verify(
                m => m.SaveUserData(It.IsAny<User>(), It.IsAny<BaseItem>(), It.IsAny<UserItemData>(), UserDataSaveReason.PlaybackFinished, It.IsAny<CancellationToken>()),
                Times.Never);
        }
        else
        {
            Assert.False(data.Played);
            Assert.Equal(HalfwayPositionTicks, data.PlaybackPositionTicks);
            userDataManager.Verify(
                m => m.SaveUserData(It.IsAny<User>(), It.IsAny<BaseItem>(), It.IsAny<UserItemData>(), UserDataSaveReason.PlaybackFinished, It.IsAny<CancellationToken>()),
                Times.Once);
        }
    }

    [Fact]
    public async Task CheckForIdlePlayback_WithoutReportedPosition_MarksPlayed()
    {
        var checkIn = DateTime.UtcNow.AddMinutes(-10);
        var user = new User("test", "default", "default");
        var episode = new Episode { Id = Guid.NewGuid(), RunTimeTicks = 60 * TimeSpan.TicksPerMinute };
        var data = new UserItemData { Key = "episode" };
        var userDataManager = CreateUserDataManager(data);
        var playbackStopped = new TaskCompletionSource<PlaybackStopEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
        var eventManager = CreateEventManager(playbackStopped);
        await using var sessionManager = CreateSessionManager(userDataManager.Object, eventManager.Object, user, episode);
        var session = await sessionManager.LogSessionActivity("Test Client", "1.0.0", "test-device", "Test Device", "127.0.0.1", user);
        session.NowPlayingItem = new BaseItemDto { Id = episode.Id, Name = "Test Episode" };
        session.LastPlaybackCheckIn = checkIn;

        var idlePlaybackCallback = typeof(Emby.Server.Implementations.Session.SessionManager)
            .GetMethod("CheckForIdlePlayback", BindingFlags.Instance | BindingFlags.NonPublic)!;
        idlePlaybackCallback.Invoke(sessionManager, new object?[] { null });

        var eventArgs = await playbackStopped.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Null(eventArgs.PlaybackPositionTicks);
        Assert.True(eventArgs.PlayedToCompletion);
        Assert.True(data.Played);
        Assert.Equal(1, data.PlayCount);
    }

    private static Mock<IUserDataManager> CreateUserDataManager(UserItemData data)
    {
        var userDataManager = new Mock<IUserDataManager>();
        userDataManager
            .Setup(m => m.GetUserData(It.IsAny<User>(), It.IsAny<BaseItem>()))
            .Returns(data);
        userDataManager
            .Setup(m => m.UpdatePlayState(It.IsAny<BaseItem>(), It.IsAny<UserItemData>(), It.IsAny<long?>()))
            .Callback<BaseItem, UserItemData, long?>((_, d, position) => d.PlaybackPositionTicks = position ?? 0)
            .Returns(false);

        return userDataManager;
    }

    private static Mock<IEventManager> CreateEventManager(TaskCompletionSource<PlaybackStopEventArgs> playbackStopped)
    {
        var eventManager = new Mock<IEventManager>();
        eventManager
            .Setup(manager => manager.PublishAsync(It.IsAny<PlaybackStopEventArgs>()))
            .Callback<PlaybackStopEventArgs>(eventArgs => playbackStopped.TrySetResult(eventArgs))
            .Returns(Task.CompletedTask);

        return eventManager;
    }

    private static Emby.Server.Implementations.Session.SessionManager CreateSessionManager(
        IUserDataManager userDataManager,
        IEventManager eventManager,
        User user,
        BaseItem item)
    {
        var configurationManager = new Mock<IServerConfigurationManager>();
        configurationManager.Setup(m => m.Configuration).Returns(new ServerConfiguration());

        var userManager = new Mock<IUserManager>();
        userManager.Setup(m => m.GetUserById(user.Id)).Returns(user);

        var libraryManager = new Mock<ILibraryManager>();
        libraryManager.Setup(m => m.GetItemById(item.Id)).Returns(item);

        return new Emby.Server.Implementations.Session.SessionManager(
            NullLogger<Emby.Server.Implementations.Session.SessionManager>.Instance,
            eventManager,
            userDataManager,
            configurationManager.Object,
            libraryManager.Object,
            userManager.Object,
            Mock.Of<IMusicManager>(),
            Mock.Of<IDtoService>(),
            Mock.Of<IImageProcessor>(),
            Mock.Of<IServerApplicationHost>(),
            Mock.Of<IDeviceManager>(),
            Mock.Of<IMediaSourceManager>(),
            Mock.Of<IHostApplicationLifetime>());
    }
}
