#nullable disable

#pragma warning disable CS1591

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AsyncKeyedLock;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Extensions;
using Jellyfin.Extensions.Json;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.MediaInfo;
using Microsoft.Extensions.Logging;

namespace Emby.Server.Implementations.Library
{
    public class MediaSourceManager : IMediaSourceManager, IDisposable
    {
        // Do not use a pipe here because Roku http requests to the server will fail, without any explicit error message.
        private const char LiveStreamIdDelimiter = '_';

        private readonly IServerApplicationHost _appHost;
        private readonly IItemRepository _itemRepo;
        private readonly IUserManager _userManager;
        private readonly ILibraryManager _libraryManager;
        private readonly IFileSystem _fileSystem;
        private readonly ILogger<MediaSourceManager> _logger;
        private readonly IUserDataManager _userDataManager;
        private readonly IMediaEncoder _mediaEncoder;
        private readonly ILocalizationManager _localizationManager;
        private readonly IApplicationPaths _appPaths;
        private readonly IDirectoryService _directoryService;
        private readonly IMediaStreamRepository _mediaStreamRepository;
        private readonly IMediaAttachmentRepository _mediaAttachmentRepository;
        private readonly ConcurrentDictionary<string, ILiveStream> _openStreams = new ConcurrentDictionary<string, ILiveStream>(StringComparer.OrdinalIgnoreCase);
        // Entries are ordered by open time and protected by the live stream lock.
        private readonly Dictionary<string, List<LiveStreamConsumer>> _liveStreamConsumers = new(StringComparer.OrdinalIgnoreCase);
        private readonly AsyncNonKeyedLocker _liveStreamLocker = new(1);
        private readonly JsonSerializerOptions _jsonOptions = JsonDefaults.Options;

        private IMediaSourceProvider[] _providers;
        private long _liveStreamOpenOrder;

        public MediaSourceManager(
            IServerApplicationHost appHost,
            IItemRepository itemRepo,
            IApplicationPaths applicationPaths,
            ILocalizationManager localizationManager,
            IUserManager userManager,
            ILibraryManager libraryManager,
            ILogger<MediaSourceManager> logger,
            IFileSystem fileSystem,
            IUserDataManager userDataManager,
            IMediaEncoder mediaEncoder,
            IDirectoryService directoryService,
            IMediaStreamRepository mediaStreamRepository,
            IMediaAttachmentRepository mediaAttachmentRepository)
        {
            _appHost = appHost;
            _itemRepo = itemRepo;
            _userManager = userManager;
            _libraryManager = libraryManager;
            _logger = logger;
            _fileSystem = fileSystem;
            _userDataManager = userDataManager;
            _mediaEncoder = mediaEncoder;
            _localizationManager = localizationManager;
            _appPaths = applicationPaths;
            _directoryService = directoryService;
            _mediaStreamRepository = mediaStreamRepository;
            _mediaAttachmentRepository = mediaAttachmentRepository;
        }

        public void AddParts(IEnumerable<IMediaSourceProvider> providers)
        {
            _providers = providers.ToArray();
        }

        public IReadOnlyList<MediaStream> GetMediaStreams(MediaStreamQuery query)
        {
            var list = _mediaStreamRepository.GetMediaStreams(query);

            foreach (var stream in list)
            {
                stream.SupportsExternalStream = StreamSupportsExternalStream(stream);
            }

            return list;
        }

        private static bool StreamSupportsExternalStream(MediaStream stream)
        {
            if (stream.IsExternal)
            {
                return true;
            }

            if (stream.IsTextSubtitleStream)
            {
                return true;
            }

            if (stream.IsPgsSubtitleStream)
            {
                return true;
            }

            if (stream.IsVobSubSubtitleStream)
            {
                return true;
            }

            return false;
        }

        public IReadOnlyList<MediaStream> GetMediaStreams(Guid itemId)
        {
            var list = GetMediaStreams(new MediaStreamQuery
            {
                ItemId = itemId
            });

            return GetMediaStreamsForItem(list);
        }

        private IReadOnlyList<MediaStream> GetMediaStreamsForItem(IReadOnlyList<MediaStream> streams)
        {
            foreach (var stream in streams)
            {
                if (stream.Type == MediaStreamType.Subtitle)
                {
                    stream.SupportsExternalStream = StreamSupportsExternalStream(stream);
                }
            }

            return streams;
        }

        /// <inheritdoc />
        public IReadOnlyList<MediaAttachment> GetMediaAttachments(MediaAttachmentQuery query)
        {
            return _mediaAttachmentRepository.GetMediaAttachments(query);
        }

        /// <inheritdoc />
        public IReadOnlyList<MediaAttachment> GetMediaAttachments(Guid itemId)
        {
            return GetMediaAttachments(new MediaAttachmentQuery
            {
                ItemId = itemId
            });
        }

        public async Task<IReadOnlyList<MediaSourceInfo>> GetPlaybackMediaSources(BaseItem item, User user, bool allowMediaProbe, bool enablePathSubstitution, CancellationToken cancellationToken)
        {
            var mediaSources = GetStaticMediaSources(item, enablePathSubstitution, user);
            ResolveSymlinkPaths(mediaSources, enablePathSubstitution);

            // If file is strm or main media stream is missing, force a metadata refresh with remote probing
            if (allowMediaProbe && mediaSources[0].Type != MediaSourceType.Placeholder
                && (item.Path.EndsWith(".strm", StringComparison.OrdinalIgnoreCase)
                    || (item.MediaType == MediaType.Video && mediaSources[0].MediaStreams.All(i => i.Type != MediaStreamType.Video))
                    || (item.MediaType == MediaType.Audio && mediaSources[0].MediaStreams.All(i => i.Type != MediaStreamType.Audio))))
            {
                await item.RefreshMetadata(
                    new MetadataRefreshOptions(_directoryService)
                    {
                        EnableRemoteContentProbe = true,
                        MetadataRefreshMode = MetadataRefreshMode.FullRefresh
                    },
                    cancellationToken).ConfigureAwait(false);

                mediaSources = GetStaticMediaSources(item, enablePathSubstitution, user);
                ResolveSymlinkPaths(mediaSources, enablePathSubstitution);
            }

            var dynamicMediaSources = await GetDynamicMediaSources(item, cancellationToken).ConfigureAwait(false);

            var list = new List<MediaSourceInfo>();

            list.AddRange(mediaSources);

            foreach (var source in dynamicMediaSources)
            {
                // Validate that this is actually possible
                if (source.SupportsDirectStream)
                {
                    source.SupportsDirectStream = SupportsDirectStream(source.Path, source.Protocol);
                }

                if (user is not null)
                {
                    SetDefaultAudioAndSubtitleStreamIndices(item, source, user);

                    if (item.MediaType == MediaType.Audio)
                    {
                        source.SupportsTranscoding = user.HasPermission(PermissionKind.EnableAudioPlaybackTranscoding);
                    }
                    else if (item.MediaType == MediaType.Video)
                    {
                        source.SupportsTranscoding = user.HasPermission(PermissionKind.EnableVideoPlaybackTranscoding);
                        source.SupportsDirectStream = user.HasPermission(PermissionKind.EnablePlaybackRemuxing);
                    }
                }

                list.Add(source);
            }

            var preferredId = mediaSources.Count > 0 && Guid.TryParse(mediaSources[0].Id, out var topSourceId)
                ? topSourceId
                : item.Id;

            return SortMediaSources(list, preferredId).ToArray();
        }

        /// <inheritdoc />>
        public MediaProtocol GetPathProtocol(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return MediaProtocol.File;
            }

            if (path.StartsWith("Rtsp", StringComparison.OrdinalIgnoreCase))
            {
                return MediaProtocol.Rtsp;
            }

            if (path.StartsWith("Rtmp", StringComparison.OrdinalIgnoreCase))
            {
                return MediaProtocol.Rtmp;
            }

            if (path.StartsWith("Http", StringComparison.OrdinalIgnoreCase))
            {
                return MediaProtocol.Http;
            }

            if (path.StartsWith("rtp", StringComparison.OrdinalIgnoreCase))
            {
                return MediaProtocol.Rtp;
            }

            if (path.StartsWith("ftp", StringComparison.OrdinalIgnoreCase))
            {
                return MediaProtocol.Ftp;
            }

            if (path.StartsWith("udp", StringComparison.OrdinalIgnoreCase))
            {
                return MediaProtocol.Udp;
            }

            return _fileSystem.IsPathFile(path) ? MediaProtocol.File : MediaProtocol.Http;
        }

        public bool SupportsDirectStream(string path, MediaProtocol protocol)
        {
            if (protocol == MediaProtocol.File)
            {
                return true;
            }

            if (protocol == MediaProtocol.Http)
            {
                if (path is not null)
                {
                    if (path.Contains(".m3u", StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }

                    return true;
                }
            }

            return false;
        }

        private async Task<IEnumerable<MediaSourceInfo>> GetDynamicMediaSources(BaseItem item, CancellationToken cancellationToken)
        {
            var tasks = _providers.Select(i => GetDynamicMediaSources(item, i, cancellationToken));
            var results = await Task.WhenAll(tasks).ConfigureAwait(false);

            return results.SelectMany(i => i);
        }

        private async Task<IEnumerable<MediaSourceInfo>> GetDynamicMediaSources(BaseItem item, IMediaSourceProvider provider, CancellationToken cancellationToken)
        {
            try
            {
                var sources = await provider.GetMediaSources(item, cancellationToken).ConfigureAwait(false);
                var list = sources.ToList();

                foreach (var mediaSource in list)
                {
                    mediaSource.InferTotalBitrate();

                    SetKeyProperties(provider, mediaSource);
                }

                return list;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting media sources");
                return [];
            }
        }

        /// <summary>
        /// Resolves symlinked file paths on the supplied sources to the real on-disk target.
        /// Skipped when <paramref name="enablePathSubstitution"/> is set because the path may
        /// already have been rewritten to a UNC/URL meant for the client to consume directly.
        /// </summary>
        private static void ResolveSymlinkPaths(IReadOnlyList<MediaSourceInfo> sources, bool enablePathSubstitution)
        {
            if (enablePathSubstitution)
            {
                return;
            }

            foreach (var source in sources)
            {
                if (source.Protocol == MediaProtocol.File
                    && FileSystemHelper.ResolveLinkTarget(source.Path, returnFinalTarget: true) is { Exists: true } target)
                {
                    source.Path = target.FullName;
                }
            }
        }

        private static void SetKeyProperties(IMediaSourceProvider provider, MediaSourceInfo mediaSource)
        {
            var prefix = provider.GetType().FullName.GetMD5().ToString("N", CultureInfo.InvariantCulture) + LiveStreamIdDelimiter;

            if (!string.IsNullOrEmpty(mediaSource.OpenToken) && !mediaSource.OpenToken.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                mediaSource.OpenToken = prefix + mediaSource.OpenToken;
            }

            if (!string.IsNullOrEmpty(mediaSource.LiveStreamId) && !mediaSource.LiveStreamId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                mediaSource.LiveStreamId = prefix + mediaSource.LiveStreamId;
            }
        }

        public async Task<MediaSourceInfo> GetMediaSource(BaseItem item, string mediaSourceId, string liveStreamId, bool enablePathSubstitution, CancellationToken cancellationToken)
        {
            if (!string.IsNullOrEmpty(liveStreamId))
            {
                return await GetLiveStream(liveStreamId, cancellationToken).ConfigureAwait(false);
            }

            var sources = await GetPlaybackMediaSources(item, null, false, enablePathSubstitution, cancellationToken).ConfigureAwait(false);

            return sources.FirstOrDefault(i => string.Equals(i.Id, mediaSourceId, StringComparison.OrdinalIgnoreCase));
        }

        public IReadOnlyList<MediaSourceInfo> GetStaticMediaSources(BaseItem item, bool enablePathSubstitution, User user = null)
        {
            ArgumentNullException.ThrowIfNull(item);

            // Clients can ask for the sources of an item that has none (a container queued by mistake).
            if (item is not IHasMediaSources hasMediaSources)
            {
                throw new ArgumentException(
                    string.Format(CultureInfo.InvariantCulture, "{0} {1} has no media sources and cannot be played.", item.GetType().Name, item.Id),
                    nameof(item));
            }

            var sources = hasMediaSources.GetMediaSources(enablePathSubstitution);

            if (user is not null)
            {
                sources = sources
                    .Where(source => !Guid.TryParse(source.Id, out var sourceId)
                        || sourceId.Equals(item.Id)
                        || _libraryManager.GetItemById<BaseItem>(sourceId, user) is not null)
                    .ToArray();

                foreach (var source in sources)
                {
                    SetDefaultAudioAndSubtitleStreamIndices(item, source, user);

                    if (item.MediaType == MediaType.Audio)
                    {
                        source.SupportsTranscoding = user.HasPermission(PermissionKind.EnableAudioPlaybackTranscoding);
                    }
                    else if (item.MediaType == MediaType.Video)
                    {
                        source.SupportsTranscoding = user.HasPermission(PermissionKind.EnableVideoPlaybackTranscoding);
                        source.SupportsDirectStream = user.HasPermission(PermissionKind.EnablePlaybackRemuxing);
                    }
                }

                sources = SetAlternateVersionResumeStates(item, sources, user);
            }

            return sources;
        }

        /// <summary>
        /// When the queried item is a primary, moves the most recently played version to the front so
        /// that resuming without an explicit source selection plays the version that was last watched.
        /// A directly queried alternate version keeps its own source first. Per-user playback position
        /// is not surfaced on the source itself; it is carried by each version's own UserData.
        /// </summary>
        /// <param name="item">The queried item.</param>
        /// <param name="sources">The item's media sources.</param>
        /// <param name="user">The user.</param>
        /// <returns>The media sources, reordered when a version drives resume.</returns>
        private IReadOnlyList<MediaSourceInfo> SetAlternateVersionResumeStates(BaseItem item, IReadOnlyList<MediaSourceInfo> sources, User user)
        {
            // For a video, multiple sources means alternate versions.
            if (item is not Video video || sources.Count < 2)
            {
                return sources;
            }

            var versions = video.GetAllVersions();
            if (versions.Count < 2)
            {
                return sources;
            }

            var userDataByVersion = _userDataManager.GetUserDataBatch(versions, user);
            var dataBySourceId = new Dictionary<string, UserItemData>(versions.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var version in versions)
            {
                if (userDataByVersion.TryGetValue(version.Id, out var data))
                {
                    dataBySourceId[version.Id.ToString("N", CultureInfo.InvariantCulture)] = data;
                }
            }

            // Reorder only for a resumable (in-progress) version;
            // a completed version has no position to resume, so it must not be pulled to the front here.
            var resumeSource = VersionPlaybackSelector.SelectMostRecentlyPlayed(
                sources,
                source => source.Id is not null ? dataBySourceId.GetValueOrDefault(source.Id) : null,
                data => data.PlaybackPositionTicks > 0);

            if (resumeSource is not null && !video.PrimaryVersionId.HasValue && !ReferenceEquals(sources[0], resumeSource))
            {
                var reordered = new List<MediaSourceInfo>(sources.Count) { resumeSource };
                reordered.AddRange(sources.Where(s => !ReferenceEquals(s, resumeSource)));
                return reordered;
            }

            return sources;
        }

        private IReadOnlyList<string> NormalizeLanguage(string language)
        {
            if (string.IsNullOrEmpty(language))
            {
                return [];
            }

            return _localizationManager.GetMediaStreamLanguageCodes(language);
        }

        private void SetDefaultSubtitleStreamIndex(MediaSourceInfo source, UserItemData userData, User user, bool allowRememberingSelection)
        {
            if (userData is not null
                && userData.SubtitleStreamIndex.HasValue
                && user.RememberSubtitleSelections
                && user.SubtitleMode != SubtitlePlaybackMode.None
                && allowRememberingSelection)
            {
                var index = userData.SubtitleStreamIndex.Value;
                // Make sure the saved index is still valid
                var savedStream = source.MediaStreams.FirstOrDefault(i => i.Type == MediaStreamType.Subtitle && i.Index == index);
                // "Only forced" rules out full tracks entirely, so a remembered one must not resurrect them.
                // The client reports whatever is playing, so an index remembered under another mode sticks forever otherwise.
                if (index == -1
                    || (savedStream is not null
                        && (user.SubtitleMode != SubtitlePlaybackMode.OnlyForced || savedStream.IsForced)))
                {
                    source.DefaultSubtitleStreamIndex = index;
                    return;
                }
            }

            var preferredSubs = NormalizeLanguage(user.SubtitleLanguagePreference);

            var defaultAudioIndex = source.DefaultAudioStreamIndex;
            var audioLanguage = defaultAudioIndex is null
                ? null
                : source.MediaStreams.Where(i => i.Type == MediaStreamType.Audio && i.Index == defaultAudioIndex).Select(i => i.Language).FirstOrDefault();

            source.DefaultSubtitleStreamIndex = MediaStreamSelector.GetDefaultSubtitleStreamIndex(
                source.MediaStreams,
                preferredSubs,
                user.SubtitleMode,
                audioLanguage);

            MediaStreamSelector.SetSubtitleStreamScores(source.MediaStreams, preferredSubs, user.SubtitleMode, audioLanguage);
        }

        private void SetDefaultAudioStreamIndex(MediaSourceInfo source, UserItemData userData, User user, bool allowRememberingSelection, string originalLanguage)
        {
            if (userData is not null && userData.AudioStreamIndex.HasValue && user.RememberAudioSelections && allowRememberingSelection)
            {
                var index = userData.AudioStreamIndex.Value;
                // Make sure the saved index is still valid
                if (source.MediaStreams.Any(i => i.Type == MediaStreamType.Audio && i.Index == index))
                {
                    source.DefaultAudioStreamIndex = index;
                    source.DefaultAudioIndexSource = AudioIndexSource.User;
                    return;
                }
            }

            if (string.Equals(user.AudioLanguagePreference, "OriginalLanguage", StringComparison.OrdinalIgnoreCase))
            {
                if (user.PlayDefaultAudioTrack)
                {
                    source.DefaultAudioStreamIndex = MediaStreamSelector.GetDefaultAudioStreamIndex(
                        source.MediaStreams,
                        NormalizeLanguage(originalLanguage),
                        user.PlayDefaultAudioTrack);
                    return;
                }

                var originalIndex = source.MediaStreams.FindIndex(i => i.Type == MediaStreamType.Audio && i.IsOriginal);

                if (!string.IsNullOrWhiteSpace(originalLanguage) && originalIndex != -1)
                {
                    var mediaLanguageOriginal = source.MediaStreams[originalIndex].Language;
                    if (NormalizeLanguage(mediaLanguageOriginal).Contains(NormalizeLanguage(originalLanguage).FirstOrDefault()))
                    {
                        source.DefaultAudioStreamIndex = originalIndex;
                        return;
                    }
                }
                else if (originalIndex != -1)
                {
                    source.DefaultAudioStreamIndex = originalIndex;
                    return;
                }
            }

            var preferredAudio = string.Equals(user.AudioLanguagePreference, "OriginalLanguage", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(originalLanguage)
                ? NormalizeLanguage(originalLanguage)
                : NormalizeLanguage(user.AudioLanguagePreference);

            source.DefaultAudioStreamIndex = MediaStreamSelector.GetDefaultAudioStreamIndex(source.MediaStreams, preferredAudio, user.PlayDefaultAudioTrack);
            if (user.PlayDefaultAudioTrack)
            {
                source.DefaultAudioIndexSource |= AudioIndexSource.Default;
            }

            if (preferredAudio.Count > 0)
            {
                source.DefaultAudioIndexSource |= AudioIndexSource.Language;
            }
        }

        public void SetDefaultAudioAndSubtitleStreamIndices(BaseItem item, MediaSourceInfo source, User user)
        {
            // Item would only be null if the app didn't supply ItemId as part of the live stream open request
            var mediaType = item?.MediaType ?? MediaType.Video;

            if (mediaType == MediaType.Video)
            {
                var userData = item is null ? null : _userDataManager.GetUserData(user, item);

                var allowRememberingSelection = item is null || item.EnableRememberingTrackSelections;

                var originalLanguage = item?.GetInheritedOriginalLanguage();

                SetDefaultAudioStreamIndex(source, userData, user, allowRememberingSelection, originalLanguage);
                SetDefaultSubtitleStreamIndex(source, userData, user, allowRememberingSelection);
            }
            else if (mediaType == MediaType.Audio)
            {
                var audio = source.MediaStreams.FirstOrDefault(i => i.Type == MediaStreamType.Audio);

                if (audio is not null)
                {
                    source.DefaultAudioStreamIndex = audio.Index;
                }
            }
        }

        private static IEnumerable<MediaSourceInfo> SortMediaSources(IEnumerable<MediaSourceInfo> sources, Guid preferredItemId = default)
        {
            // The source belonging to the queried item sorts first so it stays the default that gets played.
            var preferredId = preferredItemId.IsEmpty()
                ? null
                : preferredItemId.ToString("N", CultureInfo.InvariantCulture);

            return sources
                .OrderByDescending(i => preferredId is not null && string.Equals(i.Id, preferredId, StringComparison.OrdinalIgnoreCase))
                .ThenBy(i =>
                {
                    if (i.VideoType.HasValue && i.VideoType.Value == VideoType.VideoFile)
                    {
                        return 0;
                    }

                    return 1;
                })
                .ThenBy(i => i.Video3DFormat.HasValue ? 1 : 0)
                .ThenByDescending(i =>
                {
                    var stream = i.VideoStream;

                    return stream?.Width ?? 0;
                })
                .Where(i => i.Type != MediaSourceType.Placeholder);
        }

        public async Task<Tuple<LiveStreamResponse, IDirectStreamProvider>> OpenLiveStreamInternal(LiveStreamRequest request, CancellationToken cancellationToken)
        {
            MediaSourceInfo mediaSource;
            ILiveStream liveStream;

            using (await _liveStreamLocker.LockAsync(cancellationToken).ConfigureAwait(false))
            {
                var (provider, keyId) = GetProvider(request.OpenToken);

                try
                {
                    liveStream = await provider.OpenMediaSource(keyId, _openStreams.Values.ToList(), cancellationToken).ConfigureAwait(false);
                }
                catch (M3UTunerLimitException ex) when (!string.IsNullOrEmpty(request.ClientSessionId) && request.ItemId != Guid.Empty)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!await ReleasePendingLiveStreamForSwitch(request, ex.TunerHostIds).ConfigureAwait(false))
                    {
                        throw;
                    }

                    liveStream = await provider.OpenMediaSource(keyId, _openStreams.Values.ToList(), cancellationToken).ConfigureAwait(false);
                }

                mediaSource = liveStream.MediaSource;

                // Validate that this is actually possible
                if (mediaSource.SupportsDirectStream)
                {
                    mediaSource.SupportsDirectStream = SupportsDirectStream(mediaSource.Path, mediaSource.Protocol);
                }

                SetKeyProperties(provider, mediaSource);

                _openStreams[mediaSource.LiveStreamId] = liveStream;
                if (!string.IsNullOrEmpty(request.ClientSessionId))
                {
                    if (!_liveStreamConsumers.TryGetValue(mediaSource.LiveStreamId, out var consumers))
                    {
                        consumers = new List<LiveStreamConsumer>();
                        _liveStreamConsumers.Add(mediaSource.LiveStreamId, consumers);
                    }

                    consumers.Add(new LiveStreamConsumer(request.ClientSessionId, request.PlaySessionId, request.ItemId, ++_liveStreamOpenOrder));
                }
            }

            try
            {
                if (mediaSource.MediaStreams.Any(i => i.Index != -1) || !mediaSource.SupportsProbing)
                {
                    AddMediaInfo(mediaSource);
                }
                else
                {
                    // hack - these two values were taken from LiveTVMediaSourceProvider
                    string cacheKey = request.OpenToken;

                    await new LiveStreamHelper(_mediaEncoder, _logger, _appPaths)
                        .AddMediaInfoWithProbe(mediaSource, false, cacheKey, true, cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error probing live tv stream");
                AddMediaInfo(mediaSource);
            }

            // TODO: @bond Fix
            var json = JsonSerializer.SerializeToUtf8Bytes(mediaSource, _jsonOptions);
            _logger.LogInformation("Live stream opened: {@MediaSource}", mediaSource);
            var clone = JsonSerializer.Deserialize<MediaSourceInfo>(json, _jsonOptions);

            if (!request.UserId.IsEmpty())
            {
                var user = _userManager.GetUserById(request.UserId);
                var item = request.ItemId.IsEmpty()
                    ? null
                    : _libraryManager.GetItemById(request.ItemId);
                SetDefaultAudioAndSubtitleStreamIndices(item, clone, user);
            }

            return new Tuple<LiveStreamResponse, IDirectStreamProvider>(new LiveStreamResponse(clone), liveStream as IDirectStreamProvider);
        }

        private static void AddMediaInfo(MediaSourceInfo mediaSource)
        {
            mediaSource.DefaultSubtitleStreamIndex = null;

            // Null this out so that it will be treated like a live stream
            if (mediaSource.IsInfiniteStream)
            {
                mediaSource.RunTimeTicks = null;
            }

            var audioStream = mediaSource.MediaStreams.FirstOrDefault(i => i.Type == MediaStreamType.Audio);

            if (audioStream is null || audioStream.Index == -1)
            {
                mediaSource.DefaultAudioStreamIndex = null;
            }
            else
            {
                mediaSource.DefaultAudioStreamIndex = audioStream.Index;
            }

            var videoStream = mediaSource.MediaStreams.FirstOrDefault(i => i.Type == MediaStreamType.Video);
            if (videoStream is not null)
            {
                if (!videoStream.BitRate.HasValue)
                {
                    var width = videoStream.Width ?? 1920;

                    if (width >= 3000)
                    {
                        videoStream.BitRate = 30000000;
                    }
                    else if (width >= 1900)
                    {
                        videoStream.BitRate = 20000000;
                    }
                    else if (width >= 1200)
                    {
                        videoStream.BitRate = 8000000;
                    }
                    else if (width >= 700)
                    {
                        videoStream.BitRate = 2000000;
                    }
                }
            }

            // Try to estimate this
            mediaSource.InferTotalBitrate();
        }

        public async Task<LiveStreamResponse> OpenLiveStream(LiveStreamRequest request, CancellationToken cancellationToken)
        {
            var result = await OpenLiveStreamInternal(request, cancellationToken).ConfigureAwait(false);
            return result.Item1;
        }

        public async Task<MediaSourceInfo> GetLiveStreamMediaInfo(string id, CancellationToken cancellationToken)
        {
            // TODO probably shouldn't throw here but it is kept for "backwards compatibility"
            var liveStreamInfo = GetLiveStreamInfo(id) ?? throw new ResourceNotFoundException();

            var mediaSource = liveStreamInfo.MediaSource;

            if (liveStreamInfo is IDirectStreamProvider)
            {
                var info = await _mediaEncoder.GetMediaInfo(
                    new MediaInfoRequest
                    {
                        MediaSource = mediaSource,
                        ExtractChapters = false,
                        MediaType = DlnaProfileType.Video
                    },
                    cancellationToken).ConfigureAwait(false);

                mediaSource.MediaStreams = info.MediaStreams;
                mediaSource.Container = info.Container;
                mediaSource.Bitrate = info.Bitrate;
            }

            return mediaSource;
        }

        public async Task AddMediaInfoWithProbe(MediaSourceInfo mediaSource, bool isAudio, string cacheKey, bool addProbeDelay, bool isLiveStream, CancellationToken cancellationToken)
        {
            var originalRuntime = mediaSource.RunTimeTicks;

            var now = DateTime.UtcNow;

            MediaInfo mediaInfo = null;
            var cacheFilePath = string.IsNullOrEmpty(cacheKey) ? null : Path.Combine(_appPaths.CachePath, "mediainfo", cacheKey.GetMD5().ToString("N", CultureInfo.InvariantCulture) + ".json");

            if (!string.IsNullOrEmpty(cacheKey))
            {
                FileStream jsonStream = AsyncFile.OpenRead(cacheFilePath);
                try
                {
                    mediaInfo = await JsonSerializer.DeserializeAsync<MediaInfo>(jsonStream, _jsonOptions, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Error parsing cached media info.");
                }
                finally
                {
                    await jsonStream.DisposeAsync().ConfigureAwait(false);
                }
            }

            if (mediaInfo is null)
            {
                if (addProbeDelay)
                {
                    var delayMs = mediaSource.AnalyzeDurationMs ?? 0;
                    delayMs = Math.Max(3000, delayMs);
                    await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
                }

                if (isLiveStream)
                {
                    mediaSource.AnalyzeDurationMs = 3000;
                }

                mediaInfo = await _mediaEncoder.GetMediaInfo(
                    new MediaInfoRequest
                    {
                        MediaSource = mediaSource,
                        MediaType = isAudio ? DlnaProfileType.Audio : DlnaProfileType.Video,
                        ExtractChapters = false
                    },
                    cancellationToken).ConfigureAwait(false);

                if (cacheFilePath is not null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(cacheFilePath));
                    FileStream createStream = AsyncFile.Create(cacheFilePath);
                    await using (createStream.ConfigureAwait(false))
                    {
                        await JsonSerializer.SerializeAsync(createStream, mediaInfo, _jsonOptions, cancellationToken).ConfigureAwait(false);
                    }

                    // _logger.LogDebug("Saved media info to {0}", cacheFilePath);
                }
            }

            var mediaStreams = mediaInfo.MediaStreams;

            if (isLiveStream && !string.IsNullOrEmpty(cacheKey))
            {
                var newList = new List<MediaStream>();
                newList.AddRange(mediaStreams.Where(i => i.Type == MediaStreamType.Video).Take(1));
                newList.AddRange(mediaStreams.Where(i => i.Type == MediaStreamType.Audio).Take(1));

                foreach (var stream in newList)
                {
                    stream.Index = -1;
                    stream.Language = null;
                }

                mediaStreams = newList;
            }

            _logger.LogInformation("Live tv media info probe took {0} seconds", (DateTime.UtcNow - now).TotalSeconds.ToString(CultureInfo.InvariantCulture));

            mediaSource.Bitrate = mediaInfo.Bitrate;
            mediaSource.Container = mediaInfo.Container;
            mediaSource.Formats = mediaInfo.Formats;
            mediaSource.MediaStreams = mediaStreams;
            mediaSource.RunTimeTicks = mediaInfo.RunTimeTicks;
            mediaSource.Size = mediaInfo.Size;
            mediaSource.Timestamp = mediaInfo.Timestamp;
            mediaSource.Video3DFormat = mediaInfo.Video3DFormat;
            mediaSource.VideoType = mediaInfo.VideoType;

            mediaSource.DefaultSubtitleStreamIndex = null;

            if (isLiveStream)
            {
                // Null this out so that it will be treated like a live stream
                if (!originalRuntime.HasValue)
                {
                    mediaSource.RunTimeTicks = null;
                }
            }

            var audioStream = mediaStreams.FirstOrDefault(i => i.Type == MediaStreamType.Audio);

            if (audioStream is null || audioStream.Index == -1)
            {
                mediaSource.DefaultAudioStreamIndex = null;
            }
            else
            {
                mediaSource.DefaultAudioStreamIndex = audioStream.Index;
            }

            var videoStream = mediaStreams.FirstOrDefault(i => i.Type == MediaStreamType.Video);
            if (videoStream is not null)
            {
                if (!videoStream.BitRate.HasValue)
                {
                    var width = videoStream.Width ?? 1920;

                    if (width >= 3000)
                    {
                        videoStream.BitRate = 30000000;
                    }
                    else if (width >= 1900)
                    {
                        videoStream.BitRate = 20000000;
                    }
                    else if (width >= 1200)
                    {
                        videoStream.BitRate = 8000000;
                    }
                    else if (width >= 700)
                    {
                        videoStream.BitRate = 2000000;
                    }
                }

                // This is coming up false and preventing stream copy
                videoStream.IsAVC = null;
            }

            if (isLiveStream)
            {
                mediaSource.AnalyzeDurationMs = 3000;
            }

            // Try to estimate this
            mediaSource.InferTotalBitrate(true);
        }

        public Task<Tuple<MediaSourceInfo, IDirectStreamProvider>> GetLiveStreamWithDirectStreamProvider(string id, CancellationToken cancellationToken)
        {
            ArgumentException.ThrowIfNullOrEmpty(id);

            var info = GetLiveStreamInfo(id);
            if (info is null)
            {
                return Task.FromResult<Tuple<MediaSourceInfo, IDirectStreamProvider>>(new Tuple<MediaSourceInfo, IDirectStreamProvider>(null, null));
            }

            return Task.FromResult<Tuple<MediaSourceInfo, IDirectStreamProvider>>(new Tuple<MediaSourceInfo, IDirectStreamProvider>(info.MediaSource, info as IDirectStreamProvider));
        }

        public ILiveStream GetLiveStreamInfo(string id)
        {
            ArgumentException.ThrowIfNullOrEmpty(id);

            if (_openStreams.TryGetValue(id, out ILiveStream info))
            {
                return info;
            }

            return null;
        }

        /// <inheritdoc />
        public ILiveStream GetLiveStreamInfoByUniqueId(string uniqueId)
        {
            return _openStreams.Values.FirstOrDefault(stream => string.Equals(uniqueId, stream?.UniqueId, StringComparison.OrdinalIgnoreCase));
        }

        /// <inheritdoc />
        public IReadOnlyList<ILiveStream> GetLiveStreams(Guid channelId)
        {
            return _openStreams.Values
                .Where(stream => stream.ChannelId.Equals(channelId))
                .ToList();
        }

        public async Task<MediaSourceInfo> GetLiveStream(string id, CancellationToken cancellationToken)
        {
            var result = await GetLiveStreamWithDirectStreamProvider(id, cancellationToken).ConfigureAwait(false);
            return result.Item1;
        }

        public async Task<IReadOnlyList<MediaSourceInfo>> GetRecordingStreamMediaSources(ActiveRecordingInfo info, CancellationToken cancellationToken)
        {
            var stream = new MediaSourceInfo
            {
                EncoderPath = _appHost.GetApiUrlForLocalAccess() + "/LiveTv/LiveRecordings/" + info.Id + "/stream",
                EncoderProtocol = MediaProtocol.Http,
                Path = info.Path,
                Protocol = MediaProtocol.File,
                Id = info.Id,
                SupportsDirectPlay = false,
                SupportsDirectStream = true,
                SupportsTranscoding = true,
                IsInfiniteStream = true,
                RequiresOpening = false,
                RequiresClosing = false,
                BufferMs = 0,
                IgnoreDts = true,
                IgnoreIndex = true
            };

            await new LiveStreamHelper(_mediaEncoder, _logger, _appPaths)
                .AddMediaInfoWithProbe(stream, false, false, cancellationToken).ConfigureAwait(false);

            return [stream];
        }

        public async Task CloseLiveStream(string id)
        {
            await CloseLiveStream(id, unownedOnly: true).ConfigureAwait(false);
        }

        private async Task CloseLiveStream(string id, bool unownedOnly)
        {
            ArgumentException.ThrowIfNullOrEmpty(id);

            using (await _liveStreamLocker.LockAsync().ConfigureAwait(false))
            {
                // An ID-only close belongs to an untracked consumer, such as a recording.
                if (unownedOnly
                    && _liveStreamConsumers.TryGetValue(id, out var consumers)
                    && _openStreams.TryGetValue(id, out var stream)
                    && stream.ConsumerCount <= consumers.Count)
                {
                    return;
                }

                await ReleaseLiveStreamConsumer(id).ConfigureAwait(false);
            }
        }

        /// <inheritdoc />
        public async Task RegisterLiveStreamPlaybackReuse(string id, string clientSessionId, string playSessionId)
        {
            using (await _liveStreamLocker.LockAsync().ConfigureAwait(false))
            {
                if (_liveStreamConsumers.TryGetValue(id, out var consumers))
                {
                    var consumer = FindCurrentConsumer(consumers, clientSessionId);
                    if (consumer is not null && consumer.PlaySessionId != playSessionId && !consumer.ReusePlaySessionIds.Contains(playSessionId))
                    {
                        consumer.ReusePlaySessionIds.Add(playSessionId);
                    }
                }
            }
        }

        /// <inheritdoc />
        public async Task<bool?> ActivateLiveStreamPlayback(string id, string clientSessionId, string playSessionId)
        {
            using (await _liveStreamLocker.LockAsync().ConfigureAwait(false))
            {
                if (!_liveStreamConsumers.TryGetValue(id, out var consumers) || !consumers.Exists(c => c.ClientSessionId == clientSessionId))
                {
                    return null;
                }

                var consumer = string.IsNullOrEmpty(playSessionId)
                    ? FindCurrentConsumer(consumers, clientSessionId)
                    : consumers.FindLast(c => c.ClientSessionId == clientSessionId
                        && (c.PlaySessionId == playSessionId || c.ReusePlaySessionIds.Contains(playSessionId)));

                // Explicit opens may omit the play-session ID and supply it first at playback.
                consumer ??= consumers.FindLast(c => c.ClientSessionId == clientSessionId && string.IsNullOrEmpty(c.PlaySessionId));
                if (consumer is null)
                {
                    return false;
                }

                if (!string.IsNullOrEmpty(playSessionId) && consumer.PlaySessionId != playSessionId)
                {
                    consumer.PlaySessionId = playSessionId;
                    consumer.ReusePlaySessionIds.RemoveRange(0, consumer.ReusePlaySessionIds.IndexOf(playSessionId) + 1);
                }

                consumer.IsPlaying = true;
                for (var i = consumers.IndexOf(consumer) - 1; i >= 0; i--)
                {
                    if (consumers[i].ClientSessionId == clientSessionId)
                    {
                        consumers.RemoveAt(i);
                        await ReleaseLiveStreamConsumer(id).ConfigureAwait(false);
                    }
                }

                return true;
            }
        }

        /// <inheritdoc />
        public async Task<LiveStreamCloseResult> CloseLiveStreamPlayback(string id, string sessionId, string playSessionId)
        {
            using (await _liveStreamLocker.LockAsync().ConfigureAwait(false))
            {
                if (!_liveStreamConsumers.TryGetValue(id, out var consumers))
                {
                    return LiveStreamCloseResult.Untracked;
                }

                var consumer = string.IsNullOrEmpty(playSessionId)
                    ? FindCurrentConsumer(consumers, sessionId)
                    : consumers.FindLast(c => c.PlaySessionId == playSessionId && (sessionId is null || c.ClientSessionId == sessionId));
                if (consumer is null)
                {
                    return LiveStreamCloseResult.NoMatchingPlayback;
                }

                consumers.Remove(consumer);
                await ReleaseLiveStreamConsumer(id).ConfigureAwait(false);
                return consumer.IsPlaying || !consumers.Exists(c => c.ClientSessionId == consumer.ClientSessionId && c.IsPlaying)
                    ? LiveStreamCloseResult.ReleasedPlayback
                    : LiveStreamCloseResult.ReleasedPendingPlayback;
            }
        }

        private static LiveStreamConsumer FindCurrentConsumer(List<LiveStreamConsumer> consumers, string clientSessionId)
            => consumers.FindLast(c => c.ClientSessionId == clientSessionId && c.IsPlaying)
                ?? consumers.FindLast(c => c.ClientSessionId == clientSessionId);

        // The caller holds the live stream lock.
        private async Task<bool> ReleasePendingLiveStreamForSwitch(LiveStreamRequest request, IReadOnlyList<string> tunerHostIds)
        {
            string oldestStreamId = null;
            var oldestOpenOrder = long.MaxValue;
            var consumerCount = 0;
            foreach (var (id, stream) in _openStreams)
            {
                if (!tunerHostIds.Contains(stream.TunerHostId, StringComparer.OrdinalIgnoreCase)
                    || !_liveStreamConsumers.TryGetValue(id, out var consumers)
                    || consumers.Count == 0
                    || stream.ConsumerCount != consumers.Count
                    || consumers[0].OpenOrder >= oldestOpenOrder
                    || consumers.Exists(c => c.IsPlaying
                        || c.ClientSessionId != request.ClientSessionId
                        || c.ItemId == Guid.Empty
                        || c.ItemId == request.ItemId))
                {
                    continue;
                }

                oldestStreamId = id;
                oldestOpenOrder = consumers[0].OpenOrder;
                consumerCount = consumers.Count;
            }

            if (oldestStreamId is null)
            {
                return false;
            }

            _logger.LogInformation("Releasing pending live stream {LiveStreamId} to free a tuner slot", oldestStreamId);
            for (var i = 0; i < consumerCount; i++)
            {
                await ReleaseLiveStreamConsumer(oldestStreamId).ConfigureAwait(false);
            }

            return true;
        }

        // The caller holds the live stream lock.
        private async Task ReleaseLiveStreamConsumer(string id)
        {
            if (!_openStreams.TryGetValue(id, out var liveStream))
            {
                return;
            }

            liveStream.ConsumerCount--;
            _logger.LogInformation("Live stream {0} consumer count is now {1}", liveStream.OriginalStreamId, liveStream.ConsumerCount);

            if (liveStream.ConsumerCount <= 0)
            {
                _openStreams.TryRemove(id, out _);
                _liveStreamConsumers.Remove(id);
                _logger.LogInformation("Closing live stream {0}", id);
                await liveStream.Close().ConfigureAwait(false);
                _logger.LogInformation("Live stream {0} closed successfully", id);
            }
        }

        private (IMediaSourceProvider MediaSourceProvider, string KeyId) GetProvider(string key)
        {
            ArgumentException.ThrowIfNullOrEmpty(key);

            var keys = key.Split(LiveStreamIdDelimiter, 2);

            var provider = _providers.FirstOrDefault(i => string.Equals(i.GetType().FullName.GetMD5().ToString("N", CultureInfo.InvariantCulture), keys[0], StringComparison.OrdinalIgnoreCase));

            var splitIndex = key.IndexOf(LiveStreamIdDelimiter, StringComparison.Ordinal);
            var keyId = key.Substring(splitIndex + 1);

            return (provider, keyId);
        }

        /// <inheritdoc />
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Releases unmanaged and - optionally - managed resources.
        /// </summary>
        /// <param name="dispose"><c>true</c> to release both managed and unmanaged resources; <c>false</c> to release only unmanaged resources.</param>
        protected virtual void Dispose(bool dispose)
        {
            if (dispose)
            {
                foreach (var key in _openStreams.Keys.ToList())
                {
                    CloseLiveStream(key, unownedOnly: false).GetAwaiter().GetResult();
                }

                _liveStreamLocker.Dispose();
            }
        }

        private sealed class LiveStreamConsumer(string clientSessionId, string playSessionId, Guid itemId, long openOrder)
        {
            public string ClientSessionId { get; } = clientSessionId;

            public Guid ItemId { get; } = itemId;

            public long OpenOrder { get; } = openOrder;

            public string PlaySessionId { get; set; } = playSessionId;

            public bool IsPlaying { get; set; }

            public List<string> ReusePlaySessionIds { get; } = new();
        }
    }
}
