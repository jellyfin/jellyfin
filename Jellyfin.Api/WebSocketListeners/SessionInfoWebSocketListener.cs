using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Authentication;
using MediaBrowser.Controller.Devices;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Api.WebSocketListeners;

/// <summary>
/// Class SessionInfoWebSocketListener.
/// </summary>
public class SessionInfoWebSocketListener : BasePeriodicWebSocketListener<IEnumerable<SessionInfoDto>, WebSocketListenerState>
{
    private readonly ISessionManager _sessionManager;
    private readonly IDeviceManager _deviceManager;
    private readonly IUserManager _userManager;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="SessionInfoWebSocketListener"/> class.
    /// </summary>
    /// <param name="logger">Instance of the <see cref="ILogger{SessionInfoWebSocketListener}"/> interface.</param>
    /// <param name="sessionManager">Instance of the <see cref="ISessionManager"/> interface.</param>
    /// <param name="deviceManager">Instance of the <see cref="IDeviceManager"/> interface.</param>
    /// <param name="userManager">Instance of the <see cref="IUserManager"/> interface.</param>
    public SessionInfoWebSocketListener(
        ILogger<SessionInfoWebSocketListener> logger,
        ISessionManager sessionManager,
        IDeviceManager deviceManager,
        IUserManager userManager)
        : base(logger)
    {
        _sessionManager = sessionManager;
        _deviceManager = deviceManager;
        _userManager = userManager;

        _sessionManager.SessionStarted += OnSessionManagerSessionStarted;
        _sessionManager.SessionEnded += OnSessionManagerSessionEnded;
        _sessionManager.PlaybackStart += OnSessionManagerPlaybackStart;
        _sessionManager.PlaybackStopped += OnSessionManagerPlaybackStopped;
        _sessionManager.PlaybackProgress += OnSessionManagerPlaybackProgress;
        _sessionManager.CapabilitiesChanged += OnSessionManagerCapabilitiesChanged;
        _sessionManager.SessionActivity += OnSessionManagerSessionActivity;
    }

    /// <inheritdoc />
    protected override SessionMessageType Type => SessionMessageType.Sessions;

    /// <inheritdoc />
    protected override SessionMessageType StartType => SessionMessageType.SessionsStart;

    /// <inheritdoc />
    protected override SessionMessageType StopType => SessionMessageType.SessionsStop;

    /// <summary>
    /// Gets the data to send.
    /// </summary>
    /// <returns>Task{SystemInfo}.</returns>
    protected override Task<IEnumerable<SessionInfoDto>> GetDataToSend()
    {
        return Task.FromResult(_sessionManager.Sessions.Select(_sessionManager.ToSessionInfoDto));
    }

    /// <inheritdoc />
    protected override Task<IEnumerable<SessionInfoDto>> GetDataToSendForConnection(IWebSocketConnection connection)
    {
        var sessions = _sessionManager.Sessions;
        var connectedUser = connection.AuthorizationInfo?.User;
        if (connectedUser is null
            || connection.AuthorizationInfo!.IsApiKey
            || connectedUser.HasPermission(PermissionKind.IsAdministrator))
        {
            return Task.FromResult(sessions.Select(_sessionManager.ToSessionInfoDto));
        }

        // Reload a non-admin user, so a permission removed after the socket connected, a lockout or a
        // deletion applies to the next update, as it does for REST requests.
        var user = _userManager.GetUserById(connectedUser.Id);
        if (user is null || user.HasPermission(PermissionKind.IsDisabled))
        {
            return Task.FromResult(Enumerable.Empty<SessionInfoDto>());
        }

        if (user.HasPermission(PermissionKind.IsAdministrator))
        {
            return Task.FromResult(sessions.Select(_sessionManager.ToSessionInfoDto));
        }

        // Non-admin users get their own sessions, plus the sessions of other users they are allowed to
        // remote control, matching GET /Sessions?controllableByUserId. Without the latter, clients that
        // rely on this feed drop a cast target owned by another user.
        var userId = user.Id;
        var canControlOthers = user.HasPermission(PermissionKind.EnableRemoteControlOfOtherUsers);
        sessions = sessions.Where(s => s.ContainsUser(userId)
            || (canControlOthers
                && !s.UserId.IsEmpty()
                && s.SupportsRemoteControl
                && (string.IsNullOrWhiteSpace(s.DeviceId) || _deviceManager.CanAccessDevice(user, s.DeviceId))));

        return Task.FromResult(sessions.Select(s => HideHardwareAcceleration(_sessionManager.ToSessionInfoDto(s))));
    }

    /// <summary>
    /// Hides the hardware acceleration type from non-admin users, as GET /Sessions does.
    /// </summary>
    /// <param name="session">The session DTO to send.</param>
    /// <returns>The DTO, with a copy of its transcoding info that has no hardware acceleration type.</returns>
    private static SessionInfoDto HideHardwareAcceleration(SessionInfoDto session)
    {
        // The DTO shares its TranscodingInfo with the live session, so change a copy.
        if (session.TranscodingInfo is { } info)
        {
            session.TranscodingInfo = new TranscodingInfo
            {
                AudioCodec = info.AudioCodec,
                VideoCodec = info.VideoCodec,
                Container = info.Container,
                IsVideoDirect = info.IsVideoDirect,
                IsAudioDirect = info.IsAudioDirect,
                Bitrate = info.Bitrate,
                Framerate = info.Framerate,
                CompletionPercentage = info.CompletionPercentage,
                Width = info.Width,
                Height = info.Height,
                AudioChannels = info.AudioChannels,
                HardwareAccelerationType = HardwareAccelerationType.none,
                TranscodeReasons = info.TranscodeReasons
            };
        }

        return session;
    }

    /// <inheritdoc />
    protected override async ValueTask DisposeAsyncCore()
    {
        if (!_disposed)
        {
            _sessionManager.SessionStarted -= OnSessionManagerSessionStarted;
            _sessionManager.SessionEnded -= OnSessionManagerSessionEnded;
            _sessionManager.PlaybackStart -= OnSessionManagerPlaybackStart;
            _sessionManager.PlaybackStopped -= OnSessionManagerPlaybackStopped;
            _sessionManager.PlaybackProgress -= OnSessionManagerPlaybackProgress;
            _sessionManager.CapabilitiesChanged -= OnSessionManagerCapabilitiesChanged;
            _sessionManager.SessionActivity -= OnSessionManagerSessionActivity;
            _disposed = true;
        }

        await base.DisposeAsyncCore().ConfigureAwait(false);
    }

    /// <summary>
    /// Starts sending messages over a session info web socket.
    /// </summary>
    /// <param name="message">The message.</param>
    protected override void Start(WebSocketMessageInfo message)
    {
        // Allow all authenticated users to subscribe to session information
        if (message.Connection.AuthorizationInfo.User is null && !message.Connection.AuthorizationInfo.IsApiKey)
        {
            throw new AuthenticationException("User must be authenticated to subscribe to session Information.");
        }

        base.Start(message);
    }

    private void OnSessionManagerSessionActivity(object? sender, SessionEventArgs e)
    {
        SendData(false);
    }

    private void OnSessionManagerCapabilitiesChanged(object? sender, SessionEventArgs e)
    {
        SendData(true);
    }

    private void OnSessionManagerPlaybackProgress(object? sender, PlaybackProgressEventArgs e)
    {
        SendData(!e.IsAutomated);
    }

    private void OnSessionManagerPlaybackStopped(object? sender, PlaybackStopEventArgs e)
    {
        SendData(true);
    }

    private void OnSessionManagerPlaybackStart(object? sender, PlaybackProgressEventArgs e)
    {
        SendData(true);
    }

    private void OnSessionManagerSessionEnded(object? sender, SessionEventArgs e)
    {
        SendData(true);
    }

    private void OnSessionManagerSessionStarted(object? sender, SessionEventArgs e)
    {
        SendData(true);
    }
}
