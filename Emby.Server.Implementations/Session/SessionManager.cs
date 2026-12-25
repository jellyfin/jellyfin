#nullable disable

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Data.Events;
using Jellyfin.Data.Queries;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Entities.Security;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Extensions;
using MediaBrowser.Common.Events;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Authentication;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Devices;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Events;
using MediaBrowser.Controller.Events.Authentication;
using MediaBrowser.Controller.Events.Session;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Net;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Library;
using MediaBrowser.Model.Querying;
using MediaBrowser.Model.Session;
using MediaBrowser.Model.SyncPlay;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Audio = MediaBrowser.Controller.Entities.Audio.Audio;
using AudioBook = MediaBrowser.Controller.Entities.AudioBook;
using Episode = MediaBrowser.Controller.Entities.TV.Episode;

namespace Emby.Server.Implementations.Session
{
    /// <summary>
    /// Class SessionManager.
    /// </summary>
    public sealed class SessionManager : ISessionManager, IAsyncDisposable
    {
        // Minimum accurate played span before a (non-completed) session is recorded, to drop accidental scrubs.
        private const long MinRecordedSpanTicks = 20 * TimeSpan.TicksPerSecond;

        // A play session that never reports a stop (client vanished, network dropped) would pin its
        // watch-time accumulator forever, so entries idle for longer than this are dropped.
        private static readonly TimeSpan _playbackStateTtl = TimeSpan.FromHours(12);

        private readonly IUserDataManager _userDataManager;
        private readonly IServerConfigurationManager _config;
        private readonly ILogger<SessionManager> _logger;
        private readonly IEventManager _eventManager;
        private readonly ILibraryManager _libraryManager;
        private readonly IUserManager _userManager;
        private readonly IMusicManager _musicManager;
        private readonly IDtoService _dtoService;
        private readonly IImageProcessor _imageProcessor;
        private readonly IMediaSourceManager _mediaSourceManager;
        private readonly IServerApplicationHost _appHost;
        private readonly IDeviceManager _deviceManager;
        private readonly IPlaybackHistoryManager _playbackHistoryManager;
        private readonly CancellationTokenRegistration _shutdownCallback;
        private readonly ConcurrentDictionary<string, SessionInfo> _activeConnections
            = new(StringComparer.OrdinalIgnoreCase);

        // Per play-session watch-time accumulator: sums actual played span (pause/seek-excluded) from progress reports.
        private readonly ConcurrentDictionary<string, PlaybackSpan> _playbackStartState
            = new(StringComparer.Ordinal);

        // Per play-session snapshot of how the stream is being delivered, kept outside the SessionInfo
        // because that object is device-scoped and can be torn down (websocket close, re-login, a new
        // playback on the same device) before the final stop report arrives.
        private readonly ConcurrentDictionary<string, PlaybackDelivery> _playbackDeliveryState
            = new(StringComparer.Ordinal);

        private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, string>> _activeLiveStreamSessions
            = new(StringComparer.OrdinalIgnoreCase);

        private Timer _idleTimer;
        private Timer _inactiveTimer;

        private DtoOptions _itemInfoDtoOptions;
        private bool _disposed;

        /// <summary>
        /// Initializes a new instance of the <see cref="SessionManager"/> class.
        /// </summary>
        /// <param name="logger">Instance of <see cref="ILogger{SessionManager}"/> interface.</param>
        /// <param name="eventManager">Instance of <see cref="IEventManager"/> interface.</param>
        /// <param name="userDataManager">Instance of <see cref="IUserDataManager"/> interface.</param>
        /// <param name="serverConfigurationManager">Instance of <see cref="IServerConfigurationManager"/> interface.</param>
        /// <param name="libraryManager">Instance of <see cref="ILibraryManager"/> interface.</param>
        /// <param name="userManager">Instance of <see cref="IUserManager"/> interface.</param>
        /// <param name="musicManager">Instance of <see cref="IMusicManager"/> interface.</param>
        /// <param name="dtoService">Instance of <see cref="IDtoService"/> interface.</param>
        /// <param name="imageProcessor">Instance of <see cref="IImageProcessor"/> interface.</param>
        /// <param name="appHost">Instance of <see cref="IServerApplicationHost"/> interface.</param>
        /// <param name="deviceManager">Instance of <see cref="IDeviceManager"/> interface.</param>
        /// <param name="mediaSourceManager">Instance of <see cref="IMediaSourceManager"/> interface.</param>
        /// <param name="hostApplicationLifetime">Instance of <see cref="IHostApplicationLifetime"/> interface.</param>
        /// <param name="playbackHistoryManager">Instance of <see cref="IPlaybackHistoryManager"/> interface.</param>
        public SessionManager(
            ILogger<SessionManager> logger,
            IEventManager eventManager,
            IUserDataManager userDataManager,
            IServerConfigurationManager serverConfigurationManager,
            ILibraryManager libraryManager,
            IUserManager userManager,
            IMusicManager musicManager,
            IDtoService dtoService,
            IImageProcessor imageProcessor,
            IServerApplicationHost appHost,
            IDeviceManager deviceManager,
            IMediaSourceManager mediaSourceManager,
            IHostApplicationLifetime hostApplicationLifetime,
            IPlaybackHistoryManager playbackHistoryManager)
        {
            _logger = logger;
            _eventManager = eventManager;
            _userDataManager = userDataManager;
            _config = serverConfigurationManager;
            _libraryManager = libraryManager;
            _userManager = userManager;
            _musicManager = musicManager;
            _dtoService = dtoService;
            _imageProcessor = imageProcessor;
            _appHost = appHost;
            _deviceManager = deviceManager;
            _mediaSourceManager = mediaSourceManager;
            _playbackHistoryManager = playbackHistoryManager;
            _shutdownCallback = hostApplicationLifetime.ApplicationStopping.Register(OnApplicationStopping);

            _deviceManager.DeviceOptionsUpdated += OnDeviceManagerDeviceOptionsUpdated;
        }

        /// <summary>
        /// Occurs when playback has started.
        /// </summary>
        public event EventHandler<PlaybackProgressEventArgs> PlaybackStart;

        /// <summary>
        /// Occurs when playback has progressed.
        /// </summary>
        public event EventHandler<PlaybackProgressEventArgs> PlaybackProgress;

        /// <summary>
        /// Occurs when playback has stopped.
        /// </summary>
        public event EventHandler<PlaybackStopEventArgs> PlaybackStopped;

        /// <inheritdoc />
        public event EventHandler<SessionEventArgs> SessionStarted;

        /// <inheritdoc />
        public event EventHandler<SessionEventArgs> CapabilitiesChanged;

        /// <inheritdoc />
        public event EventHandler<SessionEventArgs> SessionEnded;

        /// <inheritdoc />
        public event EventHandler<SessionEventArgs> SessionActivity;

        /// <inheritdoc />
        public event EventHandler<SessionEventArgs> SessionControllerConnected;

        /// <summary>
        /// Gets all connections.
        /// </summary>
        /// <value>All connections.</value>
        public IEnumerable<SessionInfo> Sessions => _activeConnections.Values.OrderByDescending(c => c.LastActivityDate);

        private void OnDeviceManagerDeviceOptionsUpdated(object sender, GenericEventArgs<Tuple<string, DeviceOptions>> e)
        {
            foreach (var session in Sessions)
            {
                if (string.Equals(session.DeviceId, e.Argument.Item1, StringComparison.Ordinal))
                {
                    if (!string.IsNullOrWhiteSpace(e.Argument.Item2.CustomName))
                    {
                        session.HasCustomDeviceName = true;
                        session.DeviceName = e.Argument.Item2.CustomName;
                    }
                    else
                    {
                        session.HasCustomDeviceName = false;
                    }
                }
            }
        }

        private void CheckDisposed()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
        }

        private void OnSessionStarted(SessionInfo info)
        {
            if (!string.IsNullOrEmpty(info.DeviceId))
            {
                var capabilities = _deviceManager.GetCapabilities(info.DeviceId);

                if (capabilities is not null)
                {
                    ReportCapabilities(info, capabilities, false);
                }
            }

            _eventManager.Publish(new SessionStartedEventArgs(info));

            EventHelper.QueueEventIfNotNull(
                SessionStarted,
                this,
                new SessionEventArgs
                {
                    SessionInfo = info
                },
                _logger);
        }

        private async ValueTask OnSessionEnded(SessionInfo info)
        {
            EventHelper.QueueEventIfNotNull(
                SessionEnded,
                this,
                new SessionEventArgs
                {
                    SessionInfo = info
                },
                _logger);

            _eventManager.Publish(new SessionEndedEventArgs(info));

            await info.DisposeAsync().ConfigureAwait(false);
        }

        /// <inheritdoc />
        public void UpdateDeviceName(string sessionId, string reportedDeviceName)
        {
            var session = GetSession(sessionId);
            if (session is not null)
            {
                session.DeviceName = reportedDeviceName;
            }
        }

        /// <summary>
        /// Logs the user activity.
        /// </summary>
        /// <param name="appName">Type of the client.</param>
        /// <param name="appVersion">The app version.</param>
        /// <param name="deviceId">The device id.</param>
        /// <param name="deviceName">Name of the device.</param>
        /// <param name="remoteEndPoint">The remote end point.</param>
        /// <param name="user">The user.</param>
        /// <returns>SessionInfo.</returns>
        public async Task<SessionInfo> LogSessionActivity(
            string appName,
            string appVersion,
            string deviceId,
            string deviceName,
            string remoteEndPoint,
            User user)
        {
            CheckDisposed();

            ArgumentException.ThrowIfNullOrEmpty(appName);
            ArgumentException.ThrowIfNullOrEmpty(appVersion);
            ArgumentException.ThrowIfNullOrEmpty(deviceId);

            var activityDate = DateTime.UtcNow;
            var session = GetSessionInfo(appName, appVersion, deviceId, deviceName, remoteEndPoint, user);
            var lastActivityDate = session.LastActivityDate;
            session.LastActivityDate = activityDate;

            if (user is not null)
            {
                var userLastActivityDate = user.LastActivityDate ?? DateTime.MinValue;

                if ((activityDate - userLastActivityDate).TotalSeconds > 60)
                {
                    try
                    {
                        user.LastActivityDate = activityDate;
                        await _userManager.UpdateUserAsync(user).ConfigureAwait(false);
                    }
                    catch (DbUpdateConcurrencyException)
                    {
                        _logger.LogDebug("Error updating user's last activity date due to concurrency conflict. This is an expected event.");
                    }
                }
            }

            if ((activityDate - lastActivityDate).TotalSeconds > 10)
            {
                SessionActivity?.Invoke(
                    this,
                    new SessionEventArgs
                    {
                        SessionInfo = session
                    });
            }

            return session;
        }

        /// <inheritdoc />
        public void OnSessionControllerConnected(SessionInfo session)
        {
            EventHelper.QueueEventIfNotNull(
                SessionControllerConnected,
                this,
                new SessionEventArgs
                {
                    SessionInfo = session
                },
                _logger);
        }

        /// <inheritdoc />
        public async Task CloseIfNeededAsync(SessionInfo session)
        {
            if (!session.SessionControllers.Any(i => i.IsSessionActive))
            {
                var key = GetSessionKey(session.Client, session.DeviceId, session.UserId);

                _activeConnections.TryRemove(key, out _);
                if (!string.IsNullOrEmpty(session.PlayState?.LiveStreamId))
                {
                    await CloseLiveStreamIfNeededAsync(session.PlayState.LiveStreamId, session.Id).ConfigureAwait(false);
                }

                await OnSessionEnded(session).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task CloseLiveStreamIfNeededAsync(string liveStreamId, string sessionIdOrPlaySessionId)
        {
            bool liveStreamNeedsToBeClosed = false;

            if (_activeLiveStreamSessions.TryGetValue(liveStreamId, out var activeSessionMappings))
            {
                if (activeSessionMappings.TryRemove(sessionIdOrPlaySessionId, out var correspondingId))
                {
                    if (!string.IsNullOrEmpty(correspondingId))
                    {
                        activeSessionMappings.TryRemove(correspondingId, out _);
                    }

                    liveStreamNeedsToBeClosed = true;
                }

                if (activeSessionMappings.IsEmpty)
                {
                    _activeLiveStreamSessions.TryRemove(liveStreamId, out _);
                }
            }
            else
            {
                liveStreamNeedsToBeClosed = true;
            }

            if (liveStreamNeedsToBeClosed)
            {
                try
                {
                    await _mediaSourceManager.CloseLiveStream(liveStreamId).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error closing live stream");
                }
            }
        }

        /// <inheritdoc />
        public async ValueTask ReportSessionEnded(string sessionId)
        {
            CheckDisposed();
            var session = GetSession(sessionId, false);

            if (session is not null)
            {
                var key = GetSessionKey(session.Client, session.DeviceId, session.UserId);

                _activeConnections.TryRemove(key, out _);

                await OnSessionEnded(session).ConfigureAwait(false);
            }
        }

        private Task<MediaSourceInfo> GetMediaSource(BaseItem item, string mediaSourceId, string liveStreamId)
        {
            return _mediaSourceManager.GetMediaSource(item, mediaSourceId, liveStreamId, CancellationToken.None);
        }

        /// <summary>
        /// Updates the now playing item id.
        /// </summary>
        /// <returns>Task.</returns>
        private async Task UpdateNowPlayingItem(SessionInfo session, PlaybackProgressInfo info, BaseItem libraryItem, bool updateLastCheckInTime)
        {
            if (session is null)
            {
                return;
            }

            if (string.IsNullOrEmpty(info.MediaSourceId))
            {
                info.MediaSourceId = info.ItemId.ToString("N", CultureInfo.InvariantCulture);
            }

            if (!info.ItemId.IsEmpty() && info.Item is null && libraryItem is not null)
            {
                var current = session.NowPlayingItem;

                if (current is null || !info.ItemId.Equals(current.Id))
                {
                    var runtimeTicks = libraryItem.RunTimeTicks;

                    MediaSourceInfo mediaSource = null;
                    if (libraryItem is IHasMediaSources)
                    {
                        mediaSource = await GetMediaSource(libraryItem, info.MediaSourceId, info.LiveStreamId).ConfigureAwait(false);

                        if (mediaSource is not null)
                        {
                            runtimeTicks = mediaSource.RunTimeTicks;
                        }
                    }

                    info.Item = GetItemInfo(libraryItem, mediaSource);

                    info.Item.RunTimeTicks = runtimeTicks;
                }
                else
                {
                    info.Item = current;
                }
            }

            session.NowPlayingItem = info.Item;
            session.LastActivityDate = DateTime.UtcNow;

            if (updateLastCheckInTime)
            {
                session.LastPlaybackCheckIn = DateTime.UtcNow;
            }

            if (info.IsPaused && session.LastPausedDate is null)
            {
                session.LastPausedDate = DateTime.UtcNow;
            }
            else if (!info.IsPaused)
            {
                session.LastPausedDate = null;
            }

            session.PlayState.IsPaused = info.IsPaused;
            session.PlayState.PositionTicks = info.PositionTicks;
            session.PlayState.MediaSourceId = info.MediaSourceId;
            session.PlayState.LiveStreamId = info.LiveStreamId;
            session.PlayState.CanSeek = info.CanSeek;
            session.PlayState.IsMuted = info.IsMuted;
            session.PlayState.VolumeLevel = info.VolumeLevel;
            session.PlayState.AudioStreamIndex = info.AudioStreamIndex;
            session.PlayState.SubtitleStreamIndex = info.SubtitleStreamIndex;
            session.PlayState.PlayMethod = info.PlayMethod;
            session.PlayState.RepeatMode = info.RepeatMode;
            session.PlayState.PlaybackOrder = info.PlaybackOrder;
            session.PlaylistItemId = info.PlaylistItemId;
        }

        /// <summary>
        /// Removes the now playing item id.
        /// </summary>
        /// <param name="session">The session.</param>
        private void RemoveNowPlayingItem(SessionInfo session)
        {
            session.NowPlayingItem = null;
            session.FullNowPlayingItem = null;
            session.PlayState = new PlayerStateInfo();

            if (!string.IsNullOrEmpty(session.DeviceId))
            {
                ClearTranscodingInfo(session.DeviceId);
            }
        }

        // The user is part of the key because the client name and the device id are taken from the
        // request headers and are not bound to the access token. Without it, any authenticated user
        // could claim another user's client/device pair and take over their session.
        private static string GetSessionKey(string appName, string deviceId, Guid userId)
            => appName + deviceId + userId.ToString("N", CultureInfo.InvariantCulture);

        /// <summary>
        /// Gets the connection.
        /// </summary>
        /// <param name="appName">Type of the client.</param>
        /// <param name="appVersion">The app version.</param>
        /// <param name="deviceId">The device id.</param>
        /// <param name="deviceName">Name of the device.</param>
        /// <param name="remoteEndPoint">The remote end point.</param>
        /// <param name="user">The user.</param>
        /// <returns>SessionInfo.</returns>
        private SessionInfo GetSessionInfo(
            string appName,
            string appVersion,
            string deviceId,
            string deviceName,
            string remoteEndPoint,
            User user)
        {
            CheckDisposed();

            ArgumentException.ThrowIfNullOrEmpty(deviceId);

            var key = GetSessionKey(appName, deviceId, user?.Id ?? Guid.Empty);
            SessionInfo newSession = CreateSessionInfo(key, appName, appVersion, deviceId, deviceName, remoteEndPoint, user);
            SessionInfo sessionInfo = _activeConnections.GetOrAdd(key, newSession);
            if (ReferenceEquals(newSession, sessionInfo))
            {
                OnSessionStarted(newSession);
            }

            sessionInfo.UserId = user?.Id ?? Guid.Empty;
            sessionInfo.UserName = user?.Username;
            sessionInfo.UserPrimaryImageTag = user?.ProfileImage is null ? null : GetImageCacheTag(user);
            sessionInfo.RemoteEndPoint = remoteEndPoint;
            sessionInfo.Client = appName;

            if (!sessionInfo.HasCustomDeviceName || string.IsNullOrEmpty(sessionInfo.DeviceName))
            {
                sessionInfo.DeviceName = deviceName;
            }

            sessionInfo.ApplicationVersion = appVersion;

            if (user is null)
            {
                sessionInfo.AdditionalUsers = Array.Empty<SessionUserInfo>();
            }

            return sessionInfo;
        }

        private SessionInfo CreateSessionInfo(
            string key,
            string appName,
            string appVersion,
            string deviceId,
            string deviceName,
            string remoteEndPoint,
            User user)
        {
            var sessionInfo = new SessionInfo(this, _logger)
            {
                Client = appName,
                DeviceId = deviceId,
                ApplicationVersion = appVersion,
                Id = key.GetMD5().ToString("N", CultureInfo.InvariantCulture),
                ServerId = _appHost.SystemId
            };

            var username = user?.Username;

            sessionInfo.UserId = user?.Id ?? Guid.Empty;
            sessionInfo.UserName = username;
            sessionInfo.UserPrimaryImageTag = user?.ProfileImage is null ? null : GetImageCacheTag(user);
            sessionInfo.RemoteEndPoint = remoteEndPoint;

            if (string.IsNullOrEmpty(deviceName))
            {
                deviceName = "Network Device";
            }

            var deviceOptions = _deviceManager.GetDeviceOptions(deviceId) ?? new()
            {
                DeviceId = deviceId
            };
            if (string.IsNullOrEmpty(deviceOptions.CustomName))
            {
                sessionInfo.DeviceName = deviceName;
            }
            else
            {
                sessionInfo.DeviceName = deviceOptions.CustomName;
                sessionInfo.HasCustomDeviceName = true;
            }

            return sessionInfo;
        }

        private List<User> GetUsers(SessionInfo session)
        {
            var users = new List<User>();

            if (session.UserId.IsEmpty())
            {
                return users;
            }

            var user = _userManager.GetUserById(session.UserId);

            if (user is null)
            {
                throw new InvalidOperationException("User not found");
            }

            users.Add(user);

            users.AddRange(session.AdditionalUsers
                .Select(i => _userManager.GetUserById(i.UserId))
                .Where(i => i is not null));

            return users;
        }

        private void StartCheckTimers()
        {
            _idleTimer ??= new Timer(CheckForIdlePlayback, null, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));

            if (_config.Configuration.InactiveSessionThreshold > 0)
            {
                _inactiveTimer ??= new Timer(CheckForInactiveSteams, null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
            }
            else
            {
                StopInactiveCheckTimer();
            }
        }

        private void StopIdleCheckTimer()
        {
            if (_idleTimer is not null)
            {
                _idleTimer.Dispose();
                _idleTimer = null;
            }
        }

        private void StopInactiveCheckTimer()
        {
            if (_inactiveTimer is not null)
            {
                _inactiveTimer.Dispose();
                _inactiveTimer = null;
            }
        }

        private async void CheckForIdlePlayback(object state)
        {
            var playingSessions = Sessions.Where(i => i.NowPlayingItem is not null)
                .ToList();

            if (playingSessions.Count > 0)
            {
                var idle = playingSessions
                    .Where(i => (DateTime.UtcNow - i.LastPlaybackCheckIn).TotalMinutes > 5);

                foreach (var session in idle)
                {
                    _logger.LogDebug("Session {0} has gone idle while playing", session.Id);

                    try
                    {
                        await OnPlaybackStopped(new PlaybackStopInfo
                        {
                            Item = session.NowPlayingItem,
                            ItemId = session.NowPlayingItem is null ? Guid.Empty : session.NowPlayingItem.Id,
                            SessionId = session.Id,
                            MediaSourceId = session.PlayState?.MediaSourceId,
                            PositionTicks = session.LastPlaybackCheckInPositionTicks
                        }).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Error calling OnPlaybackStopped");
                    }
                }
            }
            else
            {
                StopIdleCheckTimer();
            }
        }

        private async void CheckForInactiveSteams(object state)
        {
            var inactiveSessions = Sessions.Where(i =>
                    i.NowPlayingItem is not null
                    && i.PlayState.IsPaused
                    && (DateTime.UtcNow - i.LastPausedDate).Value.TotalMinutes > _config.Configuration.InactiveSessionThreshold);

            foreach (var session in inactiveSessions)
            {
                _logger.LogDebug("Session {Session} has been inactive for {InactiveTime} minutes. Stopping it.", session.Id, _config.Configuration.InactiveSessionThreshold);

                try
                {
                    await SendPlaystateCommand(
                        session.Id,
                        session.Id,
                        new PlaystateRequest()
                        {
                            Command = PlaystateCommand.Stop,
                            ControllingUserId = session.UserId.ToString(),
                            SeekPositionTicks = session.PlayState?.PositionTicks
                        },
                        CancellationToken.None).ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Error calling SendPlaystateCommand for stopping inactive session {Session}.", session.Id);
                }
            }

            bool playingSessions = Sessions.Any(i => i.NowPlayingItem is not null);

            if (!playingSessions)
            {
                StopInactiveCheckTimer();
            }
        }

        private BaseItem GetNowPlayingItem(SessionInfo session, Guid itemId)
        {
            if (session is null)
            {
                return null;
            }

            var item = session.FullNowPlayingItem;
            if (item is not null && item.Id.Equals(itemId))
            {
                return item;
            }

            item = _libraryManager.GetItemById(itemId);

            session.FullNowPlayingItem = item;

            return item;
        }

        /// <summary>
        /// Resolves the item whose user data (playback position, played status) should be updated
        /// for a playback report. When an alternate version is played the client reports the displayed
        /// item as <c>ItemId</c> and the played version as <c>MediaSourceId</c>.
        /// </summary>
        /// <param name="libraryItem">The now playing (displayed) item.</param>
        /// <param name="mediaSourceId">The reported media source id.</param>
        /// <returns>The item to track progress against.</returns>
        private BaseItem GetProgressItem(BaseItem libraryItem, string mediaSourceId)
        {
            if (libraryItem is Video libraryVideo
                && !string.IsNullOrEmpty(mediaSourceId)
                && Guid.TryParse(mediaSourceId, out var mediaSourceItemId)
                && !mediaSourceItemId.Equals(libraryVideo.Id))
            {
                var versionItem = libraryVideo.GetAlternateVersion(mediaSourceItemId);
                if (versionItem is not null)
                {
                    return versionItem;
                }
            }

            return libraryItem;
        }

        /// <summary>
        /// Used to report that playback has started for an item.
        /// </summary>
        /// <param name="info">The info.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException"><c>info</c> is <c>null</c>.</exception>
        public async Task OnPlaybackStart(PlaybackStartInfo info)
        {
            CheckDisposed();

            ArgumentNullException.ThrowIfNull(info);

            var session = GetSession(info.SessionId);

            var libraryItem = info.ItemId.IsEmpty()
                ? null
                : GetNowPlayingItem(session, info.ItemId);

            await UpdateNowPlayingItem(session, info, libraryItem, true).ConfigureAwait(false);

            if (!string.IsNullOrEmpty(session.DeviceId) && info.PlayMethod != PlayMethod.Transcode)
            {
                ClearTranscodingInfo(session.DeviceId);
            }

            session.StartAutomaticProgress(info);

            var users = GetUsers(session);

            if (libraryItem is not null)
            {
                var progressItem = GetProgressItem(libraryItem, info.MediaSourceId);
                foreach (var user in users)
                {
                    OnPlaybackStart(user, progressItem);
                }
            }

            // Seed the accurate watch-time accumulator and the delivery snapshot for this play session.
            if (!string.IsNullOrEmpty(info.PlaySessionId))
            {
                var startPosition = info.PositionTicks ?? 0;
                var now = DateTime.UtcNow;
                _playbackStartState[info.PlaySessionId] = new PlaybackSpan(now, startPosition, 0, startPosition, now, true);
                RecordDelivery(session, info.PlaySessionId, info.AudioStreamIndex, info.SubtitleStreamIndex);
                SweepAbandonedPlaybackState(now);
            }

            if (!string.IsNullOrEmpty(info.LiveStreamId))
            {
                UpdateLiveStreamActiveSessionMappings(info.LiveStreamId, info.SessionId, info.PlaySessionId);
            }

            var eventArgs = new PlaybackStartEventArgs
            {
                Item = libraryItem,
                Users = users,
                MediaSourceId = info.MediaSourceId,
                MediaInfo = info.Item,
                DeviceName = session.DeviceName,
                ClientName = session.Client,
                DeviceId = session.DeviceId,
                Session = session,
                PlaybackPositionTicks = info.PositionTicks,
                PlaySessionId = info.PlaySessionId
            };

            if (info.Item is not null)
            {
                _logger.LogInformation(
                    "User {0} started playback of '{1}' ({2} {3})",
                    session.UserName,
                    info.Item.Name,
                    session.Client,
                    session.ApplicationVersion);
            }

            await _eventManager.PublishAsync(eventArgs).ConfigureAwait(false);

            // Nothing to save here
            // Fire events to inform plugins
            EventHelper.QueueEventIfNotNull(
                PlaybackStart,
                this,
                eventArgs,
                _logger);

            StartCheckTimers();
        }

        /// <summary>
        /// Called when [playback start].
        /// </summary>
        /// <param name="user">The user object.</param>
        /// <param name="item">The item.</param>
        private void OnPlaybackStart(User user, BaseItem item)
        {
            var data = _userDataManager.GetUserData(user, item);

            // For Audio items (excluding AudioBooks) the played date is set at stop time in OnPlaybackStopped,
            // based on how much of the song was played.
            if (item is not Audio || item is AudioBook)
            {
                // The play count is a projection of the recorded history, so it is left to the projection that
                // runs when the session stops. The played date of an unplayed item is set now so the item shows
                // up as in progress straight away; the projection settles it once the play is recorded. A
                // re-watch only counts once a progress or stop report gets past the resume threshold, otherwise
                // rewatch Next Up moves on from an episode that was barely started.
                if (!data.Played || !item.SupportsPositionTicksResume)
                {
                    data.LastPlayedDate = DateTime.UtcNow;
                }

                if (item.SupportsPlayedStatus && !item.SupportsPositionTicksResume)
                {
                    // An item that cannot be resumed counts as played the moment it starts. No record of
                    // observed playback can say that - the session has not produced one - so it goes in as
                    // an override, which the first recorded completion then retires.
                    data.PlayedOverride = true;
                    data.Played = true;
                }
            }

            // Playing something undoes an earlier decision to hide it from Continue Watching.
            data.ExcludedFromResume = false;

            _userDataManager.SaveUserData(user, item, data, UserDataSaveReason.PlaybackStart, CancellationToken.None);

            RestoreDismissedContainers(user, item);
        }

        /// <summary>
        /// Clears a Continue Watching dismissal from the Series and Season an item belongs to.
        /// </summary>
        /// <remarks>
        /// A container is dismissed on its own row, because it can appear purely by holding a mix of
        /// played and unplayed episodes. Nothing about playing an episode touches that row, so watching
        /// an episode of a dismissed series would otherwise leave the series hidden for good - which is
        /// the one thing the dismissal is not supposed to do.
        /// </remarks>
        private void RestoreDismissedContainers(User user, BaseItem item)
        {
            foreach (var parent in item.GetParents())
            {
                if (parent is not Series and not Season)
                {
                    continue;
                }

                var parentData = _userDataManager.GetUserData(user, parent);
                if (parentData is null || !parentData.ExcludedFromResume)
                {
                    continue;
                }

                parentData.ExcludedFromResume = false;
                _userDataManager.SaveUserData(user, parent, parentData, UserDataSaveReason.PlaybackStart, CancellationToken.None);
            }
        }

        /// <inheritdoc />
        public Task OnPlaybackProgress(PlaybackProgressInfo info)
        {
            return OnPlaybackProgress(info, false);
        }

        private void UpdateLiveStreamActiveSessionMappings(string liveStreamId, string sessionId, string playSessionId)
        {
            var activeSessionMappings = _activeLiveStreamSessions.GetOrAdd(liveStreamId, _ => new ConcurrentDictionary<string, string>());

            if (!string.IsNullOrEmpty(playSessionId))
            {
                if (!activeSessionMappings.TryGetValue(sessionId, out var currentPlaySessionId) || currentPlaySessionId != playSessionId)
                {
                    if (!string.IsNullOrEmpty(currentPlaySessionId))
                    {
                        activeSessionMappings.TryRemove(currentPlaySessionId, out _);
                    }

                    activeSessionMappings[sessionId] = playSessionId;
                    activeSessionMappings[playSessionId] = sessionId;
                }
            }
            else
            {
                if (!activeSessionMappings.TryGetValue(sessionId, out _))
                {
                    activeSessionMappings[sessionId] = string.Empty;
                }
            }
        }

        /// <summary>
        /// Used to report playback progress for an item.
        /// </summary>
        /// <param name="info">The playback progress info.</param>
        /// <param name="isAutomated">Whether this is an automated update.</param>
        /// <returns>Task.</returns>
        public async Task OnPlaybackProgress(PlaybackProgressInfo info, bool isAutomated)
        {
            CheckDisposed();

            ArgumentNullException.ThrowIfNull(info);

            var session = GetSession(info.SessionId, false);
            if (session is null)
            {
                return;
            }

            var libraryItem = info.ItemId.IsEmpty()
                ? null
                : GetNowPlayingItem(session, info.ItemId);

            await UpdateNowPlayingItem(session, info, libraryItem, !isAutomated).ConfigureAwait(false);

            if (!string.IsNullOrEmpty(session.DeviceId) && info.PlayMethod != PlayMethod.Transcode)
            {
                ClearTranscodingInfo(session.DeviceId);
            }

            var users = GetUsers(session);

            // only update saved user data on actual check-ins, not automated ones
            if (libraryItem is not null && !isAutomated)
            {
                var progressItem = GetProgressItem(libraryItem, info.MediaSourceId);
                foreach (var user in users)
                {
                    OnPlaybackProgress(user, progressItem, info);
                }
            }

            // Fold this report into the accurate watch-time accumulator (pause/seek-excluded).
            if (!string.IsNullOrEmpty(info.PlaySessionId))
            {
                if (_playbackStartState.TryGetValue(info.PlaySessionId, out var progressState))
                {
                    _playbackStartState[info.PlaySessionId] = AccumulatePlayed(progressState, info.PositionTicks ?? 0, info.IsPaused, DateTime.UtcNow);
                }

                RecordDelivery(session, info.PlaySessionId, info.AudioStreamIndex, info.SubtitleStreamIndex);
            }

            if (!string.IsNullOrEmpty(info.LiveStreamId))
            {
                UpdateLiveStreamActiveSessionMappings(info.LiveStreamId, info.SessionId, info.PlaySessionId);
            }

            var eventArgs = new PlaybackProgressEventArgs
            {
                Item = libraryItem,
                Users = users,
                PlaybackPositionTicks = session.PlayState.PositionTicks,
                MediaSourceId = session.PlayState.MediaSourceId,
                MediaInfo = info.Item,
                DeviceName = session.DeviceName,
                ClientName = session.Client,
                DeviceId = session.DeviceId,
                IsPaused = info.IsPaused,
                PlaySessionId = info.PlaySessionId,
                IsAutomated = isAutomated,
                Session = session
            };

            await _eventManager.PublishAsync(eventArgs).ConfigureAwait(false);

            PlaybackProgress?.Invoke(this, eventArgs);

            if (!isAutomated)
            {
                session.StartAutomaticProgress(info);
            }

            StartCheckTimers();
        }

        private void OnPlaybackProgress(User user, BaseItem item, PlaybackProgressInfo info)
        {
            var data = _userDataManager.GetUserData(user, item);

            var positionTicks = info.PositionTicks;

            var changed = false;

            if (positionTicks.HasValue)
            {
                var playedToCompletion = _userDataManager.UpdatePlayState(item, data, positionTicks.Value);
                if (playedToCompletion || data.PlaybackPositionTicks > 0)
                {
                    data.LastPlayedDate = DateTime.UtcNow;
                }

                changed = true;
            }

            var tracksChanged = UpdatePlaybackSettings(user, info, data);
            if (tracksChanged)
            {
                changed = true;
            }

            if (changed)
            {
                _userDataManager.SaveUserData(user, item, data, UserDataSaveReason.PlaybackProgress, CancellationToken.None);

                // A completed version marks every alternate version played and clears their resume points, so the
                // whole movie leaves Continue Watching and reads as watched everywhere. (Per-version resume positions
                // only persist while nothing has been completed yet.)
                if (data.Played == true && item is Video playedVideo)
                {
                    playedVideo.PropagatePlayedState(user, true);
                }
            }

            if ((!user.RememberAudioSelections && info.AudioStreamIndex.HasValue)
                || (!user.RememberSubtitleSelections && info.SubtitleStreamIndex.HasValue))
            {
                _userDataManager.ResetPlaybackStreamSelections(user, item);
            }
        }

        private static bool UpdatePlaybackSettings(User user, PlaybackProgressInfo info, UserItemData data)
        {
            var changed = false;

            if (user.RememberAudioSelections)
            {
                if (info.AudioStreamIndex.HasValue && data.AudioStreamIndex != info.AudioStreamIndex)
                {
                    data.AudioStreamIndex = info.AudioStreamIndex;
                    changed = true;
                }
            }
            else
            {
                if (data.AudioStreamIndex.HasValue)
                {
                    data.AudioStreamIndex = null;
                    changed = true;
                }
            }

            if (user.RememberSubtitleSelections)
            {
                if (info.SubtitleStreamIndex.HasValue && data.SubtitleStreamIndex != info.SubtitleStreamIndex)
                {
                    data.SubtitleStreamIndex = info.SubtitleStreamIndex;
                    changed = true;
                }
            }
            else
            {
                if (data.SubtitleStreamIndex.HasValue)
                {
                    data.SubtitleStreamIndex = null;
                    changed = true;
                }
            }

            return changed;
        }

        /// <summary>
        /// Used to report that playback has ended for an item.
        /// </summary>
        /// <param name="info">The info.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException"><c>info</c> is <c>null</c>.</exception>
        /// <exception cref="ArgumentOutOfRangeException"><c>info.PositionTicks</c> is <c>null</c> or negative.</exception>
        public async Task OnPlaybackStopped(PlaybackStopInfo info)
        {
            CheckDisposed();

            ArgumentNullException.ThrowIfNull(info);

            var session = GetSession(info.SessionId);

            session.StopAutomaticProgress();

            if (info.PositionTicks.HasValue && info.PositionTicks.Value < 0)
            {
                // Ensure live stream is cleaned up before throwing, to prevent tuner
                // resource leaks when stalled clients report a negative PositionTicks.
                if (!string.IsNullOrEmpty(info.LiveStreamId))
                {
                    await CloseLiveStreamIfNeededAsync(info.LiveStreamId, session.Id).ConfigureAwait(false);
                }

                throw new ArgumentOutOfRangeException(nameof(info), "The PlaybackStopInfo's PositionTicks was negative.");
            }

            var libraryItem = info.ItemId.IsEmpty()
                ? null
                : GetNowPlayingItem(session, info.ItemId);

            // Normalize
            if (string.IsNullOrEmpty(info.MediaSourceId))
            {
                info.MediaSourceId = info.ItemId.ToString("N", CultureInfo.InvariantCulture);
            }

            if (!info.ItemId.IsEmpty() && info.Item is null && libraryItem is not null)
            {
                var current = session.NowPlayingItem;

                if (current is null || !info.ItemId.Equals(current.Id))
                {
                    MediaSourceInfo mediaSource = null;

                    if (libraryItem is IHasMediaSources)
                    {
                        mediaSource = await GetMediaSource(libraryItem, info.MediaSourceId, info.LiveStreamId).ConfigureAwait(false);
                    }

                    info.Item = GetItemInfo(libraryItem, mediaSource);
                }
                else
                {
                    info.Item = current;
                }
            }

            if (info.Item is not null)
            {
                var msString = info.PositionTicks.HasValue ? (info.PositionTicks.Value / 10000).ToString(CultureInfo.InvariantCulture) : "unknown";

                _logger.LogInformation(
                    "User {0} stopped playback of '{1}' at {2}ms ({3} {4})",
                    session.UserName,
                    info.Item.Name,
                    msString,
                    session.Client,
                    session.ApplicationVersion);
            }

            if (info.NowPlayingQueue is not null)
            {
                session.NowPlayingQueue = info.NowPlayingQueue;
            }

            session.PlaylistItemId = info.PlaylistItemId;

            var delivery = GetDelivery(session, info.PlaySessionId);
            var capturedStreams = CaptureStreams(delivery, info);

            RemoveNowPlayingItem(session);

            var users = GetUsers(session);
            var playedToCompletion = false;

            if (libraryItem is not null)
            {
                var progressItem = GetProgressItem(libraryItem, info.MediaSourceId);

                // History is attributed to the primary user, so it has to record that user's completion
                // result rather than whichever user happened to be last in the loop.
                var primaryUser = users.Count > 0 ? users[0] : null;
                var primaryPlayedToCompletion = false;

                foreach (var user in users)
                {
                    playedToCompletion = OnPlaybackStopped(user, progressItem, info.PositionTicks, info.Failed);
                    if (ReferenceEquals(user, primaryUser))
                    {
                        primaryPlayedToCompletion = playedToCompletion;
                    }
                }

                if (primaryUser is not null)
                {
                    await RecordPlaybackHistoryAsync(session, primaryUser, libraryItem, info, primaryPlayedToCompletion, delivery.TranscodingInfo, capturedStreams).ConfigureAwait(false);

                    // The history has just gained (or deliberately not gained) this session, so the
                    // projection is refreshed from it rather than from what the stop handler assumed.
                    // Sessions too short to be recorded leave the totals where they were, which is why
                    // this runs unconditionally instead of only when a row was written.
                    var stats = await _playbackHistoryManager.GetUserItemStatsAsync(primaryUser.Id, libraryItem).ConfigureAwait(false);
                    _userDataManager.ApplyPlaybackStats(primaryUser, libraryItem, stats);
                }
            }

            if (!string.IsNullOrEmpty(info.LiveStreamId))
            {
                await CloseLiveStreamIfNeededAsync(info.LiveStreamId, session.Id).ConfigureAwait(false);
            }

            var eventArgs = new PlaybackStopEventArgs
            {
                Item = libraryItem,
                Users = users,
                PlaybackPositionTicks = info.PositionTicks,
                PlayedToCompletion = playedToCompletion,
                MediaSourceId = info.MediaSourceId,
                MediaInfo = info.Item,
                DeviceName = session.DeviceName,
                ClientName = session.Client,
                DeviceId = session.DeviceId,
                Session = session,
                PlaySessionId = info.PlaySessionId
            };

            await _eventManager.PublishAsync(eventArgs).ConfigureAwait(false);

            EventHelper.QueueEventIfNotNull(PlaybackStopped, this, eventArgs, _logger);
        }

        private bool OnPlaybackStopped(User user, BaseItem item, long? positionTicks, bool playbackFailed)
        {
            if (playbackFailed)
            {
                return false;
            }

            var data = _userDataManager.GetUserData(user, item);
            bool playedToCompletion;
            if (positionTicks.HasValue)
            {
                playedToCompletion = _userDataManager.UpdatePlayState(item, data, positionTicks.Value);
                if (playedToCompletion || data.PlaybackPositionTicks > 0)
                {
                    data.LastPlayedDate = DateTime.UtcNow;
                }
            }
            else
            {
                // If the client isn't able to report this, then we'll just have to make an assumption
                data.PlayCount++;
                data.Played = item.SupportsPlayedStatus;
                data.PlaybackPositionTicks = 0;
                data.LastPlayedDate = DateTime.UtcNow;
                playedToCompletion = true;
            }

            // For Audio the played date and the skip count/date are managed here at stop time rather than at start time.
            if (item is Audio and not AudioBook && positionTicks.HasValue)
            {
                UpdateAudioPlayAndSkipData(item, data, positionTicks.Value, playedToCompletion);
            }

            _userDataManager.SaveUserData(user, item, data, UserDataSaveReason.PlaybackFinished, CancellationToken.None);

            // A completed version marks every alternate version played and clears their resume points, so the
            // whole movie leaves Continue Watching and reads as watched everywhere. (Per-version resume positions
            // only persist while nothing has been completed yet.)
            if (data.Played == true && item is Video playedVideo)
            {
                playedVideo.PropagatePlayedState(user, true);
            }

            return playedToCompletion;
        }

        /// <summary>
        /// Dates a completed song as played, or counts a song stopped before the minimum resume percentage as a skip.
        /// The play count itself is projected from the recorded history once the stop has been recorded.
        /// </summary>
        /// <param name="item">The audio item.</param>
        /// <param name="data">The user data to update.</param>
        /// <param name="positionTicks">The position where playback stopped.</param>
        /// <param name="playedToCompletion">Whether the song was played to completion.</param>
        private void UpdateAudioPlayAndSkipData(BaseItem item, UserItemData data, long positionTicks, bool playedToCompletion)
        {
            if (playedToCompletion)
            {
                data.LastPlayedDate = DateTime.UtcNow;
                return;
            }

            var runtimeTicks = item.GetRunTimeTicksForPlayState();
            if (runtimeTicks <= 0)
            {
                return;
            }

            var pctIn = decimal.Divide(positionTicks, runtimeTicks) * 100;
            if (pctIn < _config.Configuration.MinAudioResumePct)
            {
                data.SkipCount++;
                data.LastSkippedDate = DateTime.UtcNow;
            }
        }

        /// <summary>
        /// Drops watch-time accumulators for play sessions that stopped reporting long ago. Piggy-backed
        /// on playback start so no timer is needed; the map only holds in-flight sessions, so it is small.
        /// </summary>
        private void SweepAbandonedPlaybackState(DateTime nowUtc)
        {
            foreach (var (key, state) in _playbackStartState)
            {
                if (nowUtc - state.LastEventUtc >= _playbackStateTtl)
                {
                    _playbackStartState.TryRemove(key, out _);
                    _playbackDeliveryState.TryRemove(key, out _);
                    _playbackHistoryManager.DiscardPendingTransfer(key);
                }
            }
        }

        private static PlaybackSpan AccumulatePlayed(
            PlaybackSpan state,
            long positionTicks,
            bool isPaused,
            DateTime nowUtc)
        {
            var accumulated = state.AccumulatedPlayedTicks;
            if (state.WasPlaying)
            {
                var positionDelta = Math.Max(0, positionTicks - state.LastPositionTicks);
                var wallDelta = Math.Max(0, (nowUtc - state.LastEventUtc).Ticks);
                accumulated += Math.Min(positionDelta, wallDelta);
            }

            return new PlaybackSpan(state.DateStarted, state.StartPositionTicks, accumulated, positionTicks, nowUtc, !isPaused);
        }

        private static PlaybackHistoryStreamInfo MapStream(MediaStream stream, PlaybackHistoryStreamOrigin origin)
        {
            var streamType = stream.Type switch
            {
                MediaStreamType.Video => PlaybackHistoryStreamType.Video,
                MediaStreamType.Audio => PlaybackHistoryStreamType.Audio,
                _ => PlaybackHistoryStreamType.Subtitle
            };

            var isVideo = stream.Type == MediaStreamType.Video;
            var isAudio = stream.Type == MediaStreamType.Audio;
            var isSubtitle = stream.Type == MediaStreamType.Subtitle;

            return new PlaybackHistoryStreamInfo
            {
                StreamType = streamType,
                Origin = origin,
                Width = isVideo ? stream.Width : null,
                Height = isVideo ? stream.Height : null,
                VideoRange = isVideo && stream.VideoRangeType != VideoRangeType.Unknown ? stream.VideoRangeType.ToString() : null,
                Codec = stream.Codec,
                Bitrate = isSubtitle ? null : stream.BitRate,
                Channels = isAudio ? stream.Channels : null,
                Language = isAudio || isSubtitle ? stream.Language : null,
                IsForced = isSubtitle ? stream.IsForced : null,
                IsHearingImpaired = isSubtitle ? stream.IsHearingImpaired : null
            };
        }

        /// <summary>
        /// Folds a start/progress report into this play session's delivery snapshot.
        /// </summary>
        private void RecordDelivery(SessionInfo session, string playSessionId, int? audioStreamIndex, int? subtitleStreamIndex)
        {
            var reported = new PlaybackDelivery(session.TranscodingInfo, audioStreamIndex, subtitleStreamIndex);

            _playbackDeliveryState.AddOrUpdate(
                playSessionId,
                reported,
                (_, existing) => reported with { TranscodingInfo = reported.TranscodingInfo ?? existing.TranscodingInfo });
        }

        /// <summary>
        /// Gets this play session's delivery snapshot, falling back to the live session for clients
        /// that report no play session id.
        /// </summary>
        private PlaybackDelivery GetDelivery(SessionInfo session, string playSessionId)
        {
            if (!string.IsNullOrEmpty(playSessionId)
                && _playbackDeliveryState.TryGetValue(playSessionId, out var snapshot))
            {
                return snapshot;
            }

            var playState = session.PlayState;
            return new PlaybackDelivery(session.TranscodingInfo, playState?.AudioStreamIndex, playState?.SubtitleStreamIndex);
        }

        private static IReadOnlyList<PlaybackHistoryStreamInfo> CaptureStreams(PlaybackDelivery delivery, PlaybackStopInfo info)
        {
            var mediaStreams = info.Item?.MediaStreams;
            if (mediaStreams is null)
            {
                return Array.Empty<PlaybackHistoryStreamInfo>();
            }

            var transcoding = delivery.TranscodingInfo;

            var selectedVideo = mediaStreams
                .Where(s => s.Type == MediaStreamType.Video)
                .OrderByDescending(s => s.IsDefault)
                .FirstOrDefault();

            MediaStream selectedAudio = null;
            var audioStreams = mediaStreams.Where(s => s.Type == MediaStreamType.Audio).ToList();
            if (audioStreams.Count > 0)
            {
                var audioIndex = delivery.AudioStreamIndex;
                selectedAudio = audioIndex.HasValue
                    ? audioStreams.Find(s => s.Index == audioIndex.Value)
                    : null;
                selectedAudio ??= audioStreams.Find(s => s.IsDefault) ?? audioStreams[0];
            }

            MediaStream selectedSubtitle = null;
            var subtitleIndex = delivery.SubtitleStreamIndex;
            if (subtitleIndex.HasValue && subtitleIndex.Value >= 0)
            {
                selectedSubtitle = mediaStreams.FirstOrDefault(s => s.Type == MediaStreamType.Subtitle && s.Index == subtitleIndex.Value);
            }

            var selected = new[] { selectedVideo, selectedAudio, selectedSubtitle };
            var streams = new List<PlaybackHistoryStreamInfo>();

            foreach (var stream in selected)
            {
                if (stream is null)
                {
                    continue;
                }

                streams.Add(MapStream(stream, PlaybackHistoryStreamOrigin.Source));

                // Delivered: same as source unless that track was transcoded.
                var delivered = MapStream(stream, PlaybackHistoryStreamOrigin.Delivered);
                if (transcoding is not null)
                {
                    if (stream.Type == MediaStreamType.Video && !transcoding.IsVideoDirect)
                    {
                        delivered.Width = transcoding.Width ?? delivered.Width;
                        delivered.Height = transcoding.Height ?? delivered.Height;
                        delivered.Codec = transcoding.VideoCodec ?? delivered.Codec;

                        // The transcode reports neither the target video bitrate nor the output range (tone
                        // mapping may change it), so neither is carried over from the source track.
                        delivered.VideoRange = null;
                        delivered.Bitrate = null;
                    }
                    else if (stream.Type == MediaStreamType.Audio && !transcoding.IsAudioDirect)
                    {
                        delivered.Codec = transcoding.AudioCodec ?? delivered.Codec;
                        delivered.Channels = transcoding.AudioChannels ?? delivered.Channels;

                        // The transcode does not report a per-track audio bitrate.
                        delivered.Bitrate = null;
                    }
                }

                streams.Add(delivered);
            }

            return streams;
        }

        private static int? ComputeNetworkBitrate(TranscodingInfo transcoding, PlaybackStopInfo info, IReadOnlyList<PlaybackHistoryStreamInfo> streams)
        {
            if (transcoding?.Bitrate is int transcodeBitrate && transcodeBitrate > 0)
            {
                return transcodeBitrate;
            }

            var source = info.Item?.MediaSources?
                .FirstOrDefault(m => string.Equals(m.Id, info.MediaSourceId, StringComparison.OrdinalIgnoreCase));
            if (source?.Bitrate is int sourceBitrate && sourceBitrate > 0)
            {
                return sourceBitrate;
            }

            var summed = streams
                .Where(s => s.Origin == PlaybackHistoryStreamOrigin.Source && s.Bitrate.HasValue)
                .Sum(s => s.Bitrate!.Value);
            return summed > 0 ? summed : null;
        }

        private async Task RecordPlaybackHistoryAsync(SessionInfo session, User user, BaseItem item, PlaybackStopInfo info, bool playedToCompletion, TranscodingInfo transcodingInfo, IReadOnlyList<PlaybackHistoryStreamInfo> streams)
        {
            var hasPlaySession = !string.IsNullOrEmpty(info.PlaySessionId);
            PlaybackSpan startState = default;
            var haveStartState = hasPlaySession && _playbackStartState.TryRemove(info.PlaySessionId!, out startState);
            if (hasPlaySession)
            {
                _playbackDeliveryState.TryRemove(info.PlaySessionId!, out _);
            }

            void DiscardMeasuredBytes()
            {
                if (hasPlaySession)
                {
                    _playbackHistoryManager.DiscardPendingTransfer(info.PlaySessionId!);
                }
            }

            if (info.Failed)
            {
                DiscardMeasuredBytes();
                return;
            }

            var dateStopped = DateTime.UtcNow;
            var stopPositionTicks = info.PositionTicks ?? 0;

            DateTime dateStarted;
            long startPositionTicks;
            long playedDurationTicks;
            if (haveStartState)
            {
                dateStarted = startState.DateStarted;
                startPositionTicks = startState.StartPositionTicks;
                playedDurationTicks = AccumulatePlayed(startState, stopPositionTicks, false, dateStopped).AccumulatedPlayedTicks;
            }
            else
            {
                dateStarted = dateStopped;
                startPositionTicks = stopPositionTicks;
                playedDurationTicks = 0;
            }

            if (!playedToCompletion && playedDurationTicks < MinRecordedSpanTicks)
            {
                DiscardMeasuredBytes();
                return;
            }

            var historyInfo = new PlaybackHistoryInfo
            {
                DateStarted = dateStarted,
                DateStopped = dateStopped,
                StartPositionTicks = startPositionTicks,
                StopPositionTicks = stopPositionTicks,
                RunTimeTicks = item.RunTimeTicks,
                PlayedDurationTicks = playedDurationTicks,
                PlayedToCompletion = playedToCompletion,
                PlaySessionId = info.PlaySessionId,
                MediaSourceId = info.MediaSourceId,
                Transcoded = transcodingInfo is not null,
                Bitrate = ComputeNetworkBitrate(transcodingInfo, info, streams),
                DeviceId = session.DeviceId,
                DeviceName = session.DeviceName,
                ClientName = session.Client,
                Streams = streams
            };

            try
            {
                await _playbackHistoryManager.RecordPlaybackAsync(user, item, historyInfo).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error recording playback history for item {ItemId}", item.Id);
            }
        }

        /// <summary>
        /// Gets the session.
        /// </summary>
        /// <param name="sessionId">The session identifier.</param>
        /// <param name="throwOnMissing">if set to <c>true</c> [throw on missing].</param>
        /// <returns>SessionInfo.</returns>
        /// <exception cref="ResourceNotFoundException">
        /// No session with an Id equal to <c>sessionId</c> was found
        /// and <c>throwOnMissing</c> is <c>true</c>.
        /// </exception>
        private SessionInfo GetSession(string sessionId, bool throwOnMissing = true)
        {
            var session = Sessions.FirstOrDefault(i => string.Equals(i.Id, sessionId, StringComparison.Ordinal));
            if (session is null && throwOnMissing)
            {
                throw new ResourceNotFoundException(
                    string.Format(CultureInfo.InvariantCulture, "Session {0} not found.", sessionId));
            }

            return session;
        }

        private SessionInfo GetSessionToRemoteControl(string sessionId)
        {
            // Accept either device id or session id
            var session = Sessions.FirstOrDefault(i => string.Equals(i.Id, sessionId, StringComparison.Ordinal));

            if (session is null)
            {
                throw new ResourceNotFoundException(
                    string.Format(CultureInfo.InvariantCulture, "Session {0} not found.", sessionId));
            }

            return session;
        }

        /// <inheritdoc />
        public SessionInfoDto ToSessionInfoDto(SessionInfo sessionInfo)
        {
            return new SessionInfoDto
            {
                PlayState = sessionInfo.PlayState,
                AdditionalUsers = sessionInfo.AdditionalUsers,
                Capabilities = _deviceManager.ToClientCapabilitiesDto(sessionInfo.Capabilities),
                RemoteEndPoint = sessionInfo.RemoteEndPoint,
                PlayableMediaTypes = sessionInfo.PlayableMediaTypes,
                Id = sessionInfo.Id,
                UserId = sessionInfo.UserId,
                UserName = sessionInfo.UserName,
                Client = sessionInfo.Client,
                LastActivityDate = sessionInfo.LastActivityDate,
                LastPlaybackCheckIn = sessionInfo.LastPlaybackCheckIn,
                LastPausedDate = sessionInfo.LastPausedDate,
                DeviceName = sessionInfo.DeviceName,
                DeviceType = sessionInfo.DeviceType,
                NowPlayingItem = sessionInfo.NowPlayingItem,
                NowViewingItem = sessionInfo.NowViewingItem,
                DeviceId = sessionInfo.DeviceId,
                ApplicationVersion = sessionInfo.ApplicationVersion,
                TranscodingInfo = sessionInfo.TranscodingInfo,
                IsActive = sessionInfo.IsActive,
                SupportsMediaControl = sessionInfo.SupportsMediaControl,
                SupportsRemoteControl = sessionInfo.SupportsRemoteControl,
                NowPlayingQueue = sessionInfo.NowPlayingQueue,
                HasCustomDeviceName = sessionInfo.HasCustomDeviceName,
                PlaylistItemId = sessionInfo.PlaylistItemId,
                ServerId = sessionInfo.ServerId,
                UserPrimaryImageTag = sessionInfo.UserPrimaryImageTag,
                SupportedCommands = sessionInfo.SupportedCommands
            };
        }

        /// <inheritdoc />
        public Task SendMessageCommand(string controllingSessionId, string sessionId, MessageCommand command, CancellationToken cancellationToken)
        {
            CheckDisposed();

            var generalCommand = new GeneralCommand
            {
                Name = GeneralCommandType.DisplayMessage
            };

            generalCommand.Arguments["Header"] = command.Header;
            generalCommand.Arguments["Text"] = command.Text;

            if (command.TimeoutMs.HasValue)
            {
                generalCommand.Arguments["TimeoutMs"] = command.TimeoutMs.Value.ToString(CultureInfo.InvariantCulture);
            }

            return SendGeneralCommand(controllingSessionId, sessionId, generalCommand, cancellationToken);
        }

        /// <inheritdoc />
        public Task SendGeneralCommand(string controllingSessionId, string sessionId, GeneralCommand command, CancellationToken cancellationToken)
        {
            CheckDisposed();

            var session = GetSessionToRemoteControl(sessionId);

            if (!string.IsNullOrEmpty(controllingSessionId))
            {
                var controllingSession = GetSession(controllingSessionId);
                AssertCanControl(session, controllingSession);
            }

            return SendMessageToSession(session, SessionMessageType.GeneralCommand, command, cancellationToken);
        }

        private static async Task SendMessageToSession<T>(SessionInfo session, SessionMessageType name, T data, CancellationToken cancellationToken)
        {
            var controllers = session.SessionControllers;
            var messageId = Guid.NewGuid();

            foreach (var controller in controllers)
            {
                await controller.SendMessage(name, messageId, data, cancellationToken).ConfigureAwait(false);
            }
        }

        private static Task SendMessageToSessions<T>(IEnumerable<SessionInfo> sessions, SessionMessageType name, T data, CancellationToken cancellationToken)
        {
            IEnumerable<Task> GetTasks()
            {
                var messageId = Guid.NewGuid();
                foreach (var session in sessions)
                {
                    var controllers = session.SessionControllers;
                    foreach (var controller in controllers)
                    {
                        yield return controller.SendMessage(name, messageId, data, cancellationToken);
                    }
                }
            }

            return Task.WhenAll(GetTasks());
        }

        /// <inheritdoc />
        public async Task SendPlayCommand(string controllingSessionId, string sessionId, PlayRequest command, CancellationToken cancellationToken)
        {
            CheckDisposed();

            var session = GetSessionToRemoteControl(sessionId);

            var user = session.UserId.IsEmpty() ? null : _userManager.GetUserById(session.UserId);

            List<BaseItem> items;

            if (command.PlayCommand == PlayCommand.PlayInstantMix)
            {
                items = command.ItemIds.SelectMany(i => TranslateItemForInstantMix(i, user))
                    .ToList();

                command.PlayCommand = PlayCommand.PlayNow;
            }
            else
            {
                var list = new List<BaseItem>();
                foreach (var itemId in command.ItemIds)
                {
                    var subItems = TranslateItemForPlayback(itemId, user);
                    list.AddRange(subItems);
                }

                items = list;
            }

            if (command.PlayCommand == PlayCommand.PlayShuffle)
            {
                items.Shuffle();
                command.PlayCommand = PlayCommand.PlayNow;
            }

            command.ItemIds = items.Select(i => i.Id).ToArray();

            if (user is not null)
            {
                if (items.Any(i => i.GetPlayAccess(user) != PlayAccess.Full))
                {
                    throw new ArgumentException(
                        string.Format(CultureInfo.InvariantCulture, "{0} is not allowed to play media.", user.Username));
                }
            }

            if (user is not null
                && command.ItemIds.Length == 1
                && user.EnableNextEpisodeAutoPlay
                && _libraryManager.GetItemById(command.ItemIds[0]) is Episode episode)
            {
                var series = episode.Series;
                if (series is not null)
                {
                    var episodes = series.GetEpisodes(
                            user,
                            new DtoOptions(false)
                            {
                                EnableImages = false
                            },
                            user.DisplayMissingEpisodes)
                        .Where(i => !i.IsVirtualItem)
                        .SkipWhile(i => !i.Id.Equals(episode.Id))
                        .ToList();

                    if (episodes.Count > 0)
                    {
                        command.ItemIds = episodes.Select(i => i.Id).ToArray();
                    }
                }
            }

            if (!string.IsNullOrEmpty(controllingSessionId))
            {
                var controllingSession = GetSession(controllingSessionId);
                AssertCanControl(session, controllingSession);
                if (!controllingSession.UserId.IsEmpty())
                {
                    command.ControllingUserId = controllingSession.UserId;
                }
            }

            await SendMessageToSession(session, SessionMessageType.Play, command, cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task SendSyncPlayCommand(string sessionId, SendCommand command, CancellationToken cancellationToken)
        {
            CheckDisposed();
            var session = GetSession(sessionId);
            await SendMessageToSession(session, SessionMessageType.SyncPlayCommand, command, cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task SendSyncPlayGroupUpdate<T>(string sessionId, GroupUpdate<T> command, CancellationToken cancellationToken)
        {
            CheckDisposed();
            var session = GetSession(sessionId);
            await SendMessageToSession(session, SessionMessageType.SyncPlayGroupUpdate, command, cancellationToken).ConfigureAwait(false);
        }

        private IEnumerable<BaseItem> TranslateItemForPlayback(Guid id, User user)
        {
            var item = _libraryManager.GetItemById(id);

            if (item is null)
            {
                _logger.LogError("A nonexistent item Id {0} was passed into TranslateItemForPlayback", id);
                return Array.Empty<BaseItem>();
            }

            if (item is IItemByName byName)
            {
                // A by-name item tags containers as well as leaves: a music genre tags its artists,
                // and a by-name artist row is not a folder, so IsFolder does not exclude it here.
                return byName.GetTaggedItems(new InternalItemsQuery(user)
                {
                    IsFolder = false,
                    Recursive = true,
                    DtoOptions = new DtoOptions(false)
                    {
                        EnableImages = false,
                        Fields = new[]
                        {
                            ItemFields.SortName
                        }
                    },
                    IsVirtualItem = false,
                    OrderBy = new[] { (ItemSortBy.SortName, SortOrder.Ascending) }
                }).Where(i => i is not IItemByName);
            }

            if (item.IsFolder)
            {
                var folder = (Folder)item;

                return folder.GetItemList(new InternalItemsQuery(user)
                {
                    Recursive = true,
                    IsFolder = false,
                    DtoOptions = new DtoOptions(false)
                    {
                        EnableImages = false,
                        Fields = new ItemFields[]
                        {
                            ItemFields.SortName
                        }
                    },
                    IsVirtualItem = false,
                    OrderBy = new[] { (ItemSortBy.SortName, SortOrder.Ascending) }
                });
            }

            return new[] { item };
        }

        private List<BaseItem> TranslateItemForInstantMix(Guid id, User user)
        {
            var item = _libraryManager.GetItemById(id);

            if (item is null)
            {
                _logger.LogError("A nonexistent item Id {0} was passed into TranslateItemForInstantMix", id);
                return new List<BaseItem>();
            }

            return _musicManager.GetInstantMixFromItem(item, user, new DtoOptions(false) { EnableImages = false }).ToList();
        }

        /// <inheritdoc />
        public Task SendBrowseCommand(string controllingSessionId, string sessionId, BrowseRequest command, CancellationToken cancellationToken)
        {
            var generalCommand = new GeneralCommand
            {
                Name = GeneralCommandType.DisplayContent,
                Arguments =
                {
                    ["ItemId"] = command.ItemId,
                    ["ItemName"] = command.ItemName,
                    ["ItemType"] = command.ItemType.ToString()
                }
            };

            return SendGeneralCommand(controllingSessionId, sessionId, generalCommand, cancellationToken);
        }

        /// <inheritdoc />
        public Task SendPlaystateCommand(string controllingSessionId, string sessionId, PlaystateRequest command, CancellationToken cancellationToken)
        {
            CheckDisposed();

            var session = GetSessionToRemoteControl(sessionId);

            if (!string.IsNullOrEmpty(controllingSessionId))
            {
                var controllingSession = GetSession(controllingSessionId);
                AssertCanControl(session, controllingSession);
                if (!controllingSession.UserId.IsEmpty())
                {
                    command.ControllingUserId = controllingSession.UserId.ToString("N", CultureInfo.InvariantCulture);
                }
            }

            return SendMessageToSession(session, SessionMessageType.Playstate, command, cancellationToken);
        }

        private void AssertCanControl(SessionInfo session, SessionInfo controllingSession)
        {
            ArgumentNullException.ThrowIfNull(session);

            ArgumentNullException.ThrowIfNull(controllingSession);

            var controllingUserId = controllingSession.UserId;

            // Controlling a session is always allowed when:
            // - the caller has no associated user (an API key, which is a privileged context),
            // - the target session is public (has no owning user), or
            // - the caller's user is associated with the target session.
            // Controlling a session owned by a different user requires the
            // EnableRemoteControlOfOtherUsers permission.
            if (controllingUserId.IsEmpty()
                || session.UserId.IsEmpty()
                || session.ContainsUser(controllingUserId))
            {
                return;
            }

            var controllingUser = _userManager.GetUserById(controllingUserId);
            if (controllingUser is null
                || !controllingUser.HasPermission(PermissionKind.EnableRemoteControlOfOtherUsers))
            {
                throw new SecurityException("The current user does not have permission to remote control other users.");
            }
        }

        private void AssertCanAttachUser(SessionInfo controllingSession, Guid userId)
        {
            var controllingUserId = controllingSession.UserId;

            // Playback reported by a session is also written to the user data of its additional users,
            // so attaching anyone but the calling user requires administrative privileges.
            if (controllingUserId.IsEmpty() || controllingUserId.Equals(userId))
            {
                return;
            }

            var controllingUser = _userManager.GetUserById(controllingUserId);
            if (controllingUser is null
                || !controllingUser.HasPermission(PermissionKind.IsAdministrator))
            {
                throw new SecurityException("The current user does not have permission to attach another user to a session.");
            }
        }

        /// <summary>
        /// Sends the restart required message.
        /// </summary>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>Task.</returns>
        public Task SendRestartRequiredNotification(CancellationToken cancellationToken)
        {
            CheckDisposed();

            return SendMessageToSessions(Sessions, SessionMessageType.RestartRequired, string.Empty, cancellationToken);
        }

        /// <summary>
        /// Adds the additional user.
        /// </summary>
        /// <param name="controllingSessionId">The controlling session identifier.</param>
        /// <param name="sessionId">The session identifier.</param>
        /// <param name="userId">The user identifier.</param>
        /// <exception cref="SecurityException">The controlling user is not allowed to attach the user to the session.</exception>
        /// <exception cref="ArgumentException">The requested user is already the primary user of the session.</exception>
        public void AddAdditionalUser(string controllingSessionId, string sessionId, Guid userId)
        {
            CheckDisposed();

            var session = GetSession(sessionId);

            if (!string.IsNullOrEmpty(controllingSessionId))
            {
                var controllingSession = GetSession(controllingSessionId);
                AssertCanControl(session, controllingSession);
                AssertCanAttachUser(controllingSession, userId);
            }

            if (session.UserId.Equals(userId))
            {
                throw new ArgumentException("The requested user is already the primary user of the session.");
            }

            if (session.AdditionalUsers.All(i => !i.UserId.Equals(userId)))
            {
                var user = _userManager.GetUserById(userId)
                    ?? throw new ArgumentException("The requested user does not exist.");
                var newUser = new SessionUserInfo
                {
                    UserId = userId,
                    UserName = user.Username
                };

                session.AdditionalUsers = [.. session.AdditionalUsers, newUser];
            }
        }

        /// <summary>
        /// Removes the additional user.
        /// </summary>
        /// <param name="controllingSessionId">The controlling session identifier.</param>
        /// <param name="sessionId">The session identifier.</param>
        /// <param name="userId">The user identifier.</param>
        /// <exception cref="SecurityException">The controlling user is not allowed to control the session.</exception>
        /// <exception cref="ArgumentException">The requested user is already the primary user of the session.</exception>
        public void RemoveAdditionalUser(string controllingSessionId, string sessionId, Guid userId)
        {
            CheckDisposed();

            var session = GetSession(sessionId);

            if (!string.IsNullOrEmpty(controllingSessionId))
            {
                AssertCanControl(session, GetSession(controllingSessionId));
            }

            if (session.UserId.Equals(userId))
            {
                throw new ArgumentException("The requested user is already the primary user of the session.");
            }

            var user = session.AdditionalUsers.FirstOrDefault(i => i.UserId.Equals(userId));

            if (user is not null)
            {
                var list = session.AdditionalUsers.ToList();
                list.Remove(user);

                session.AdditionalUsers = list.ToArray();
            }
        }

        /// <summary>
        /// Authenticates the new session.
        /// </summary>
        /// <param name="request">The authenticationrequest.</param>
        /// <returns>The authentication result.</returns>
        public Task<AuthenticationResult> AuthenticateNewSession(AuthenticationRequest request)
        {
            return AuthenticateNewSessionInternal(request, true);
        }

        /// <summary>
        /// Directly authenticates the session without enforcing password.
        /// </summary>
        /// <param name="request">The authentication request.</param>
        /// <returns>The authentication result.</returns>
        public Task<AuthenticationResult> AuthenticateDirect(AuthenticationRequest request)
        {
            return AuthenticateNewSessionInternal(request, false);
        }

        internal async Task<AuthenticationResult> AuthenticateNewSessionInternal(AuthenticationRequest request, bool enforcePassword)
        {
            CheckDisposed();

            ArgumentException.ThrowIfNullOrEmpty(request.App);
            ArgumentException.ThrowIfNullOrEmpty(request.DeviceId);
            ArgumentException.ThrowIfNullOrEmpty(request.DeviceName);
            ArgumentException.ThrowIfNullOrEmpty(request.AppVersion);

            User user = null;
            if (!request.UserId.IsEmpty())
            {
                user = _userManager.GetUserById(request.UserId);
            }

            user ??= _userManager.GetUserByName(request.Username);

            if (enforcePassword)
            {
                user = await _userManager.AuthenticateUser(
                    request.Username,
                    request.Password,
                    request.RemoteEndPoint,
                    true).ConfigureAwait(false);
            }

            if (user is null)
            {
                await _eventManager.PublishAsync(new AuthenticationRequestEventArgs(request)).ConfigureAwait(false);
                throw new AuthenticationException("Invalid username or password entered.");
            }

            if (!string.IsNullOrEmpty(request.DeviceId)
                && !_deviceManager.CanAccessDevice(user, request.DeviceId))
            {
                throw new SecurityException("User is not allowed access from this device.");
            }

            int sessionsCount = Sessions.Count(i => i.UserId.Equals(user.Id));
            int maxActiveSessions = user.MaxActiveSessions;
            _logger.LogInformation("Current/Max sessions for user {User}: {Sessions}/{Max}", user.Username, sessionsCount, maxActiveSessions);
            if (maxActiveSessions >= 1 && sessionsCount >= maxActiveSessions)
            {
                throw new SecurityException("User is at their maximum number of sessions.");
            }

            var token = await GetAuthorizationToken(user, request.DeviceId, request.App, request.AppVersion, request.DeviceName).ConfigureAwait(false);

            var session = await LogSessionActivity(
                request.App,
                request.AppVersion,
                request.DeviceId,
                request.DeviceName,
                request.RemoteEndPoint,
                user).ConfigureAwait(false);

            var returnResult = new AuthenticationResult
            {
                User = _userManager.GetUserDto(user, request.RemoteEndPoint),
                SessionInfo = ToSessionInfoDto(session),
                AccessToken = token,
                ServerId = _appHost.SystemId
            };

            await _eventManager.PublishAsync(new AuthenticationResultEventArgs(returnResult)).ConfigureAwait(false);
            return returnResult;
        }

        internal async Task<string> GetAuthorizationToken(User user, string deviceId, string app, string appVersion, string deviceName)
        {
            // This should be validated above, but if it isn't don't delete all tokens.
            ArgumentException.ThrowIfNullOrEmpty(deviceId);

            var existing = _deviceManager.GetDevices(
                new DeviceQuery
                {
                    DeviceId = deviceId,
                    UserId = user.Id
                }).Items;

            foreach (var auth in existing)
            {
                try
                {
                    // Logout any existing sessions for the user on this device
                    await Logout(auth).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error while logging out existing session.");
                }
            }

            _logger.LogInformation("Creating new access token for user {0}", user.Id);
            var device = await _deviceManager.CreateDevice(new Device(user.Id, app, appVersion, deviceName, deviceId)).ConfigureAwait(false);

            return device.AccessToken;
        }

        /// <inheritdoc />
        public async Task Logout(string accessToken)
        {
            CheckDisposed();

            ArgumentException.ThrowIfNullOrEmpty(accessToken);

            var existing = _deviceManager.GetDevices(
                new DeviceQuery
                {
                    Limit = 1,
                    AccessToken = accessToken
                }).Items;

            if (existing.Count > 0)
            {
                await Logout(existing[0]).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task Logout(Device device)
        {
            CheckDisposed();

            _logger.LogInformation("Logging out {0} ({1}) for user {2}", device.DeviceName, device.DeviceId, device.UserId);

            await _deviceManager.DeleteDevice(device).ConfigureAwait(false);

            var sessions = Sessions
                .Where(i => string.Equals(i.DeviceId, device.DeviceId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            foreach (var session in sessions)
            {
                try
                {
                    await ReportSessionEnded(session.Id).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error reporting session ended");
                }
            }
        }

        /// <inheritdoc />
        public async Task RevokeUserTokens(Guid userId, string currentAccessToken)
        {
            CheckDisposed();

            var existing = _deviceManager.GetDevices(new DeviceQuery
            {
                UserId = userId
            });

            foreach (var info in existing.Items)
            {
                if (!string.Equals(currentAccessToken, info.AccessToken, StringComparison.OrdinalIgnoreCase))
                {
                    await Logout(info).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Reports the capabilities.
        /// </summary>
        /// <param name="controllingSessionId">The controlling session identifier.</param>
        /// <param name="sessionId">The session identifier.</param>
        /// <param name="capabilities">The capabilities.</param>
        /// <exception cref="SecurityException">The controlling user is not allowed to control the session.</exception>
        public void ReportCapabilities(string controllingSessionId, string sessionId, ClientCapabilities capabilities)
        {
            CheckDisposed();

            var session = GetSession(sessionId);

            if (!string.IsNullOrEmpty(controllingSessionId))
            {
                AssertCanControl(session, GetSession(controllingSessionId));
            }

            ReportCapabilities(session, capabilities, true);
        }

        private void ReportCapabilities(
            SessionInfo session,
            ClientCapabilities capabilities,
            bool saveCapabilities)
        {
            session.Capabilities = capabilities;

            if (saveCapabilities)
            {
                CapabilitiesChanged?.Invoke(
                    this,
                    new SessionEventArgs
                    {
                        SessionInfo = session
                    });

                _deviceManager.SaveCapabilities(session.DeviceId, capabilities);
            }
        }

        /// <summary>
        /// Converts a BaseItem to a BaseItemInfo.
        /// </summary>
        private BaseItemDto GetItemInfo(BaseItem item, MediaSourceInfo mediaSource)
        {
            ArgumentNullException.ThrowIfNull(item);

            var dtoOptions = _itemInfoDtoOptions;

            if (_itemInfoDtoOptions is null)
            {
                dtoOptions = new DtoOptions
                {
                    AddProgramRecordingInfo = false
                };

                var fields = dtoOptions.Fields.ToList();

                fields.Remove(ItemFields.CanDelete);
                fields.Remove(ItemFields.CanDownload);
                fields.Remove(ItemFields.ChildCount);
                fields.Remove(ItemFields.CustomRating);
                fields.Remove(ItemFields.DateLastMediaAdded);
                fields.Remove(ItemFields.DateLastRefreshed);
                fields.Remove(ItemFields.DateLastSaved);
                fields.Remove(ItemFields.DisplayPreferencesId);
                fields.Remove(ItemFields.Etag);
                fields.Remove(ItemFields.ItemCounts);
                fields.Remove(ItemFields.MediaSourceCount);
                fields.Remove(ItemFields.MediaStreams);
                fields.Remove(ItemFields.MediaSources);
                fields.Remove(ItemFields.People);
                fields.Remove(ItemFields.PlayAccess);
                fields.Remove(ItemFields.People);
                fields.Remove(ItemFields.ProductionLocations);
                fields.Remove(ItemFields.RecursiveItemCount);
                fields.Remove(ItemFields.RemoteTrailers);
                fields.Remove(ItemFields.SeasonUserData);
                fields.Remove(ItemFields.Settings);
                fields.Remove(ItemFields.SortName);
                fields.Remove(ItemFields.Tags);

                dtoOptions.Fields = fields.ToArray();

                _itemInfoDtoOptions = dtoOptions;
            }

            var info = _dtoService.GetBaseItemDto(item, dtoOptions);

            if (mediaSource is not null)
            {
                info.MediaStreams = mediaSource.MediaStreams.ToArray();
            }

            return info;
        }

        private string GetImageCacheTag(User user)
        {
            try
            {
                return _imageProcessor.GetImageCacheTag(user);
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Error getting image information for profile image");
                return null;
            }
        }

        /// <inheritdoc />
        public void ReportNowViewingItem(string controllingSessionId, string sessionId, string itemId)
        {
            ArgumentException.ThrowIfNullOrEmpty(itemId);

            var item = _libraryManager.GetItemById(new Guid(itemId));
            var session = GetSession(sessionId);

            if (!string.IsNullOrEmpty(controllingSessionId))
            {
                AssertCanControl(session, GetSession(controllingSessionId));
            }

            session.NowViewingItem = GetItemInfo(item, null);
        }

        /// <inheritdoc />
        public void ReportTranscodingInfo(string deviceId, TranscodingInfo info)
        {
            var session = Sessions.FirstOrDefault(i =>
                string.Equals(i.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));

            if (session is not null)
            {
                session.TranscodingInfo = info;
            }
        }

        /// <inheritdoc />
        public void ClearTranscodingInfo(string deviceId)
        {
            ReportTranscodingInfo(deviceId, null);
        }

        /// <inheritdoc />
        public SessionInfo GetSession(string deviceId, string client, string version)
        {
            return Sessions.FirstOrDefault(i =>
                string.Equals(i.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(i.Client, client, StringComparison.OrdinalIgnoreCase));
        }

        /// <inheritdoc />
        public Task<SessionInfo> GetSessionByAuthenticationToken(Device info, string deviceId, string remoteEndpoint, string appVersion)
        {
            ArgumentNullException.ThrowIfNull(info);

            var user = info.UserId.IsEmpty()
                ? null
                : _userManager.GetUserById(info.UserId);

            appVersion = string.IsNullOrEmpty(appVersion)
                ? info.AppVersion
                : appVersion;

            var deviceName = info.DeviceName;
            var appName = info.AppName;

            if (string.IsNullOrEmpty(deviceId))
            {
                deviceId = info.DeviceId;
            }

            // Prevent argument exception
            if (string.IsNullOrEmpty(appVersion))
            {
                appVersion = "1";
            }

            return LogSessionActivity(appName, appVersion, deviceId, deviceName, remoteEndpoint, user);
        }

        /// <inheritdoc />
        public async Task<SessionInfo> GetSessionByAuthenticationToken(string token, string deviceId, string remoteEndpoint)
        {
            var items = _deviceManager.GetDevices(new DeviceQuery
            {
                AccessToken = token,
                Limit = 1
            }).Items;

            if (items.Count == 0)
            {
                return null;
            }

            return await GetSessionByAuthenticationToken(items[0], deviceId, remoteEndpoint, null).ConfigureAwait(false);
        }

        /// <inheritdoc/>
        public IReadOnlyList<SessionInfoDto> GetSessions(
            Guid userId,
            string deviceId,
            int? activeWithinSeconds,
            Guid? controllableUserToCheck,
            bool isApiKey)
        {
            var result = Sessions;
            if (!string.IsNullOrEmpty(deviceId))
            {
                result = result.Where(i => string.Equals(i.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));
            }

            var userCanControlOthers = false;
            var userIsAdmin = false;
            User user = null;

            if (isApiKey)
            {
                userCanControlOthers = true;
                userIsAdmin = true;
            }
            else if (!userId.IsEmpty())
            {
                user = _userManager.GetUserById(userId);
                if (user is not null)
                {
                    userCanControlOthers = user.HasPermission(PermissionKind.EnableRemoteControlOfOtherUsers);
                    userIsAdmin = user.HasPermission(PermissionKind.IsAdministrator);
                }
                else
                {
                    return [];
                }
            }

            if (!controllableUserToCheck.IsNullOrEmpty())
            {
                result = result.Where(i => i.SupportsRemoteControl);

                var controlledUser = _userManager.GetUserById(controllableUserToCheck.Value);
                if (controlledUser is null)
                {
                    return [];
                }

                if (!controlledUser.HasPermission(PermissionKind.EnableSharedDeviceControl))
                {
                    // Controlled user has device sharing disabled
                    result = result.Where(i => !i.UserId.IsEmpty());
                }

                if (!userCanControlOthers)
                {
                    // User cannot control other user's sessions, validate user id.
                    result = result.Where(i => i.UserId.IsEmpty() || i.ContainsUser(userId));
                }

                result = result.Where(i =>
                {
                    if (isApiKey)
                    {
                        return true;
                    }

                    if (user is null)
                    {
                        return false;
                    }

                    return string.IsNullOrWhiteSpace(i.DeviceId) || _deviceManager.CanAccessDevice(user, i.DeviceId);
                });
            }
            else if (!userIsAdmin)
            {
                // Request isn't from administrator, limit to "own" sessions.
                result = result.Where(i => i.UserId.IsEmpty() || i.ContainsUser(userId));
            }

            if (!userIsAdmin)
            {
                // Don't report acceleration type for non-admin users.
                result = result.Select(r =>
                {
                    if (r.TranscodingInfo is not null)
                    {
                        r.TranscodingInfo.HardwareAccelerationType = HardwareAccelerationType.none;
                    }

                    return r;
                });
            }

            if (activeWithinSeconds.HasValue && activeWithinSeconds.Value > 0)
            {
                var minActiveDate = DateTime.UtcNow.AddSeconds(0 - activeWithinSeconds.Value);
                result = result.Where(i => i.LastActivityDate >= minActiveDate);
            }

            return result.Select(ToSessionInfoDto).ToList();
        }

        /// <inheritdoc />
        public Task SendMessageToAdminSessions<T>(SessionMessageType name, T data, CancellationToken cancellationToken)
        {
            CheckDisposed();

            var adminUserIds = _userManager.GetUsers()
                .Where(i => i.HasPermission(PermissionKind.IsAdministrator))
                .Select(i => i.Id)
                .ToList();

            return SendMessageToUserSessions(adminUserIds, name, data, cancellationToken);
        }

        /// <inheritdoc />
        public Task SendMessageToUserSessions<T>(List<Guid> userIds, SessionMessageType name, Func<T> dataFn, CancellationToken cancellationToken)
        {
            CheckDisposed();

            var sessions = Sessions.Where(i => userIds.Any(i.ContainsUser)).ToList();

            if (sessions.Count == 0)
            {
                return Task.CompletedTask;
            }

            return SendMessageToSessions(sessions, name, dataFn(), cancellationToken);
        }

        /// <inheritdoc />
        public Task SendMessageToUserSessions<T>(List<Guid> userIds, SessionMessageType name, T data, CancellationToken cancellationToken)
        {
            CheckDisposed();

            var sessions = Sessions.Where(i => userIds.Any(i.ContainsUser));
            return SendMessageToSessions(sessions, name, data, cancellationToken);
        }

        /// <inheritdoc />
        public Task SendMessageToUserDeviceSessions<T>(string deviceId, SessionMessageType name, T data, CancellationToken cancellationToken)
        {
            CheckDisposed();

            var sessions = Sessions.Where(i => string.Equals(i.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));

            return SendMessageToSessions(sessions, name, data, cancellationToken);
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return;
            }

            foreach (var session in _activeConnections.Values)
            {
                await session.DisposeAsync().ConfigureAwait(false);
            }

            if (_idleTimer is not null)
            {
                await _idleTimer.DisposeAsync().ConfigureAwait(false);
                _idleTimer = null;
            }

            if (_inactiveTimer is not null)
            {
                await _inactiveTimer.DisposeAsync().ConfigureAwait(false);
                _inactiveTimer = null;
            }

            await _shutdownCallback.DisposeAsync().ConfigureAwait(false);

            _deviceManager.DeviceOptionsUpdated -= OnDeviceManagerDeviceOptionsUpdated;
            _disposed = true;
        }

        private async void OnApplicationStopping()
        {
            _logger.LogInformation("Sending shutdown notifications");
            try
            {
                var messageType = _appHost.ShouldRestart ? SessionMessageType.ServerRestarting : SessionMessageType.ServerShuttingDown;

                await SendMessageToSessions(Sessions, messageType, string.Empty, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error sending server shutdown notifications");
            }

            // Close open websockets to allow Kestrel to shut down cleanly
            foreach (var session in _activeConnections.Values)
            {
                await session.DisposeAsync().ConfigureAwait(false);
            }

            _activeConnections.Clear();
            _activeLiveStreamSessions.Clear();
        }

        /// <summary>
        /// The running watch-time accumulation for one in-flight play session.
        /// </summary>
        /// <param name="DateStarted">When the session began.</param>
        /// <param name="StartPositionTicks">The resume point the session started from.</param>
        /// <param name="AccumulatedPlayedTicks">Time actually played so far, excluding pauses and seeks.</param>
        /// <param name="LastPositionTicks">Media position at the last report.</param>
        /// <param name="LastEventUtc">Wall-clock time of the last report.</param>
        /// <param name="WasPlaying">Whether playback was running as of the last report.</param>
        private readonly record struct PlaybackSpan(
            DateTime DateStarted,
            long StartPositionTicks,
            long AccumulatedPlayedTicks,
            long LastPositionTicks,
            DateTime LastEventUtc,
            bool WasPlaying);

        /// <summary>
        /// How a play session is being delivered, as last reported by the client.
        /// </summary>
        /// <param name="TranscodingInfo">The transcode in use, or <c>null</c> for a direct play.</param>
        /// <param name="AudioStreamIndex">The selected source audio stream index.</param>
        /// <param name="SubtitleStreamIndex">The selected source subtitle stream index.</param>
        private readonly record struct PlaybackDelivery(
            TranscodingInfo TranscodingInfo,
            int? AudioStreamIndex,
            int? SubtitleStreamIndex);
    }
}
