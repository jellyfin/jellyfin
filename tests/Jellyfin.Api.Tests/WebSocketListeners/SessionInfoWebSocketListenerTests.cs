using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Api.WebSocketListeners;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Devices;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Api.Tests.WebSocketListeners;

public class SessionInfoWebSocketListenerTests
{
    private readonly User _owner = new("owner", "default", "default");
    private readonly User _viewer = new("viewer", "default", "default");

    [Fact]
    public async Task GetDataToSendForConnection_Should_OnlyIncludeOwnSessions_WhenUserCannotControlOthers()
    {
        var sessions = new[]
        {
            CreateSession("viewer-phone", _viewer.Id, "phone", controllable: true),
            CreateSession("owner-tv", _owner.Id, "tv", controllable: true)
        };

        var data = await GetData(_viewer, _viewer, sessions);

        Assert.Equal(["viewer-phone"], data.Select(s => s.Id));
    }

    [Fact]
    public async Task GetDataToSendForConnection_Should_IncludeControllableSessionsOfOtherUsers_WhenUserCanControlOthers()
    {
        _viewer.SetPermission(PermissionKind.EnableRemoteControlOfOtherUsers, true);
        var sharedSession = CreateSession("owner-shared", _owner.Id, "shared", controllable: false);
        sharedSession.AdditionalUsers = [new SessionUserInfo { UserId = _viewer.Id }];
        var sessions = new[]
        {
            CreateSession("viewer-phone", _viewer.Id, "phone", controllable: false),
            sharedSession,
            CreateSession("owner-tv", _owner.Id, "tv", controllable: true),
            CreateSession("owner-browser", _owner.Id, "browser", controllable: false),
            CreateSession("owner-hidden-tv", _owner.Id, "hidden", controllable: true),
            CreateSession("ownerless-tv", Guid.Empty, "public", controllable: true)
        };

        var data = await GetData(_viewer, _viewer, sessions);

        Assert.Equal(["viewer-phone", "owner-shared", "owner-tv"], data.Select(s => s.Id));
    }

    [Fact]
    public async Task GetDataToSendForConnection_Should_ApplyCurrentPermissions_WhenChangedAfterConnecting()
    {
        var connectedAs = new User(_viewer.Username, "default", "default") { Id = _viewer.Id };
        connectedAs.SetPermission(PermissionKind.EnableRemoteControlOfOtherUsers, true);
        var sessions = new[]
        {
            CreateSession("viewer-phone", _viewer.Id, "phone", controllable: true),
            CreateSession("owner-tv", _owner.Id, "tv", controllable: true)
        };

        var data = await GetData(connectedAs, _viewer, sessions);

        Assert.Equal(["viewer-phone"], data.Select(s => s.Id));
    }

    [Fact]
    public async Task GetDataToSendForConnection_Should_SendNothing_WhenUserWasDisabledAfterConnecting()
    {
        var connectedAs = new User(_viewer.Username, "default", "default") { Id = _viewer.Id };
        _viewer.SetPermission(PermissionKind.IsDisabled, true);
        var sessions = new[] { CreateSession("viewer-phone", _viewer.Id, "phone", controllable: true) };

        var data = await GetData(connectedAs, _viewer, sessions);

        Assert.Empty(data);
    }

    [Fact]
    public async Task GetDataToSendForConnection_Should_SendNothing_WhenUserWasDeletedAfterConnecting()
    {
        var sessions = new[] { CreateSession("viewer-phone", _viewer.Id, "phone", controllable: true) };

        var data = await GetData(_viewer, _owner, sessions);

        Assert.Empty(data);
    }

    [Fact]
    public async Task GetDataToSendForConnection_Should_HideHardwareAcceleration_WhenUserIsNotAdministrator()
    {
        _viewer.SetPermission(PermissionKind.EnableRemoteControlOfOtherUsers, true);
        var session = CreateSession("owner-tv", _owner.Id, "tv", controllable: true);
        session.TranscodingInfo = new TranscodingInfo { HardwareAccelerationType = HardwareAccelerationType.vaapi };

        var data = await GetData(_viewer, _viewer, [session]);

        Assert.Equal(HardwareAccelerationType.none, data.Single().TranscodingInfo!.HardwareAccelerationType);
        Assert.Equal(HardwareAccelerationType.vaapi, session.TranscodingInfo.HardwareAccelerationType);
    }

    [Fact]
    public async Task GetDataToSendForConnection_Should_IncludeAllSessionsUnchanged_WhenUserIsAdministrator()
    {
        _viewer.SetPermission(PermissionKind.IsAdministrator, true);
        var transcoding = CreateSession("owner-tv", _owner.Id, "tv", controllable: false);
        transcoding.TranscodingInfo = new TranscodingInfo { HardwareAccelerationType = HardwareAccelerationType.vaapi };
        var sessions = new[]
        {
            CreateSession("viewer-phone", _viewer.Id, "phone", controllable: false),
            transcoding
        };

        var data = await GetData(_viewer, _viewer, sessions);

        Assert.Equal(["viewer-phone", "owner-tv"], data.Select(s => s.Id));
        Assert.Equal(HardwareAccelerationType.vaapi, data.Last().TranscodingInfo!.HardwareAccelerationType);
    }

    private static SessionInfo CreateSession(string id, Guid userId, string deviceId, bool controllable)
    {
        var controller = new Mock<ISessionController>();
        controller.Setup(c => c.SupportsMediaControl).Returns(controllable);

        return new SessionInfo(Mock.Of<ISessionManager>(), NullLogger.Instance)
        {
            Id = id,
            UserId = userId,
            DeviceId = deviceId,
            Capabilities = new ClientCapabilities { SupportsMediaControl = controllable },
            SessionControllers = [controller.Object]
        };
    }

    // connectedAs is the user captured when the socket authenticated; currentUser is what the user manager returns now.
    private static async Task<List<SessionInfoDto>> GetData(User connectedAs, User currentUser, IReadOnlyList<SessionInfo> sessions)
    {
        var sessionManager = new Mock<ISessionManager>();
        sessionManager.Setup(m => m.Sessions).Returns(sessions);
        sessionManager.Setup(m => m.ToSessionInfoDto(It.IsAny<SessionInfo>()))
            .Returns((SessionInfo s) => new SessionInfoDto { Id = s.Id, UserId = s.UserId, TranscodingInfo = s.TranscodingInfo });

        var deviceManager = new Mock<IDeviceManager>();
        deviceManager.Setup(m => m.CanAccessDevice(It.IsAny<User>(), It.IsAny<string>()))
            .Returns((User _, string deviceId) => deviceId != "hidden");

        var userManager = new Mock<IUserManager>();
        userManager.Setup(m => m.GetUserById(currentUser.Id)).Returns(currentUser);

        var connection = new Mock<IWebSocketConnection>();
        connection.Setup(c => c.AuthorizationInfo).Returns(new AuthorizationInfo { User = connectedAs });

        await using var listener = new TestListener(sessionManager.Object, deviceManager.Object, userManager.Object);
        return (await listener.GetData(connection.Object)).ToList();
    }

    private sealed class TestListener(ISessionManager sessionManager, IDeviceManager deviceManager, IUserManager userManager)
        : SessionInfoWebSocketListener(NullLogger<SessionInfoWebSocketListener>.Instance, sessionManager, deviceManager, userManager)
    {
        public Task<IEnumerable<SessionInfoDto>> GetData(IWebSocketConnection connection)
            => GetDataToSendForConnection(connection);
    }
}
