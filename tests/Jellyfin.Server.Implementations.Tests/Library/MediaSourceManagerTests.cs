using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AutoFixture;
using AutoFixture.AutoMoq;
using Castle.Components.DictionaryAdapter;
using Emby.Server.Implementations.IO;
using Emby.Server.Implementations.Library;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Devices;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Events;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.MediaSegments;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Globalization;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Model.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Library
{
    public class MediaSourceManagerTests
    {
        private readonly MediaSourceManager _mediaSourceManager;
        private readonly Mock<IUserDataManager> _mockUserDataManager;
        private readonly Mock<ILocalizationManager> _mockLocalizationManager;
        private Video _item;
        private User _user;

        public MediaSourceManagerTests()
        {
            IFixture fixture = new Fixture().Customize(new AutoMoqCustomization { ConfigureMembers = true });
            fixture.Inject<IFileSystem>(fixture.Create<ManagedFileSystem>());

            _mockUserDataManager = fixture.Freeze<Mock<IUserDataManager>>();
            _mockUserDataManager.Setup(m => m.GetUserData(It.IsAny<User>(), It.IsAny<BaseItem>())).Returns(new UserItemData() { Key = "key" });

            _mockLocalizationManager = fixture.Create<Mock<ILocalizationManager>>();
            _mockLocalizationManager.Setup(m => m.FindLanguageInfo(It.IsAny<string>())).Returns((string s) => string.IsNullOrEmpty(s) ? null : new CultureDto(s, s, s, new EditableList<string> { s }));
            fixture.Inject(_mockLocalizationManager.Object);

            _mediaSourceManager = fixture.Create<MediaSourceManager>();

            _item = new Video { Id = Guid.NewGuid(), OwnerId = Guid.Empty, ParentId = Guid.Empty };

            _user = fixture.Create<User>();
        }

        [Theory]
        [InlineData(@"C:\mydir\myfile.ext", MediaProtocol.File)]
        [InlineData("/mydir/myfile.ext", MediaProtocol.File)]
        [InlineData("file:///mydir/myfile.ext", MediaProtocol.File)]
        [InlineData("http://example.com/stream.m3u8", MediaProtocol.Http)]
        [InlineData("https://example.com/stream.m3u8", MediaProtocol.Http)]
        [InlineData("rtsp://media.example.com:554/twister/audiotrack", MediaProtocol.Rtsp)]
        public void GetPathProtocol_ValidArg_Correct(string path, MediaProtocol expected)
            => Assert.Equal(expected, _mediaSourceManager.GetPathProtocol(path));

        [Theory]
        [InlineData(5, "eng", "eng", false, true)]
        [InlineData(5, "eng", "eng", true, true)]
        [InlineData(2, "ger", "eng", false, true)]
        [InlineData(2, "ger", "eng", true, true)]
        [InlineData(1, "fre", "eng", false, true)]
        [InlineData(2, "fre", "eng", true, true)]
        [InlineData(5, "OriginalLanguage", "eng", false, false)]
        [InlineData(4, "OriginalLanguage", "eng", false, true)]
        [InlineData(5, "OriginalLanguage", "eng", true, false)]
        [InlineData(5, "OriginalLanguage", "eng", true, true)]
        [InlineData(2, "OriginalLanguage", "jpn", true, true)]
        [InlineData(2, "OriginalLanguage", "jpn", false, true)]
        [InlineData(2, "OriginalLanguage", "jpn,eng", false, true)]
        [InlineData(4, "OriginalLanguage", null, false, true)]
        [InlineData(2, "OriginalLanguage", null, true, true)]
        [InlineData(4, "OriginalLanguage", "", false, true)]
        [InlineData(2, "OriginalLanguage", "", false, false)]
        [InlineData(2, "OriginalLanguage", "ger", false, true)]
        [InlineData(2, "OriginalLanguage", "ger", false, false)]
        [InlineData(1, "OriginalLanguage", "fre", false, false)]
        [InlineData(2, "OriginalLanguage", "fre", true, true)]
        [InlineData(2, "OriginalLanguage", "fre", true, false)]
        public void SetDefaultAudioStreamIndex_Index_Correct(
            int expectedIndex,
            string prefferedLanguage,
            string? originalLanguage,
            bool playDefault,
            bool originalExist)
        {
            var streams = new MediaStream[]
            {
                new()
                {
                    Index = 0,
                    Type = MediaStreamType.Video,
                    IsDefault = true
                },
                new()
                {
                    Index = 1,
                    Type = MediaStreamType.Audio,
                    Language = "fre",
                    IsDefault = false,
                    IsOriginal = false
                },
                new()
                {
                    Index = 2,
                    Type = MediaStreamType.Audio,
                    Language = "jpn",
                    IsDefault = true,
                    IsOriginal = false
                },
                new()
                {
                    Index = 3,
                    Type = MediaStreamType.Audio,
                    Language = "eng",
                    IsDefault = false,
                    IsOriginal = false
                },
                new()
                {
                    Index = 4,
                    Type = MediaStreamType.Audio,
                    Language = "eng",
                    IsDefault = false,
                    IsOriginal = originalExist,
                },
                new()
                {
                    Index = 5,
                    Type = MediaStreamType.Audio,
                    Language = "eng",
                    IsDefault = true,
                    IsOriginal = false,
                }
            };
            var mediaInfo = new MediaSourceInfo
            {
                MediaStreams = streams
            };
            _user.AudioLanguagePreference = prefferedLanguage;
            _user.PlayDefaultAudioTrack = playDefault;
            _item.OriginalLanguage = originalLanguage;

            _mediaSourceManager.SetDefaultAudioAndSubtitleStreamIndices(_item, mediaInfo, _user);
            Assert.Equal(expectedIndex, mediaInfo.DefaultAudioStreamIndex);
        }

        [Fact]
        public void SetDefaultAudioStreamIndex_VariantPreference_MatchesBaseCodeTrack()
        {
            _mockLocalizationManager
                .Setup(m => m.FindLanguageInfo("pt-br"))
                .Returns(new CultureDto("pt-br", "Portuguese (Brazil)", "pt-br", ["pt-br", "por"]));

            var mediaInfo = new MediaSourceInfo
            {
                MediaStreams = new MediaStream[]
                {
                    new() { Index = 0, Type = MediaStreamType.Video, IsDefault = true },
                    new() { Index = 1, Type = MediaStreamType.Audio, Language = "eng", IsDefault = true },
                    new() { Index = 2, Type = MediaStreamType.Audio, Language = "por", IsDefault = false }
                }
            };

            _user.AudioLanguagePreference = "pt-br";
            _user.PlayDefaultAudioTrack = false;

            _mediaSourceManager.SetDefaultAudioAndSubtitleStreamIndices(_item, mediaInfo, _user);

            Assert.Equal(2, mediaInfo.DefaultAudioStreamIndex);
        }

        [Theory]
        // A remembered full track must not survive a switch to "only forced" (it falls through to
        // the forced track here); a remembered forced track and "off" still must.
        [InlineData(SubtitlePlaybackMode.OnlyForced, 2, 3)]
        [InlineData(SubtitlePlaybackMode.OnlyForced, 3, 3)]
        [InlineData(SubtitlePlaybackMode.OnlyForced, -1, -1)]
        [InlineData(SubtitlePlaybackMode.Default, 2, 2)]
        [InlineData(SubtitlePlaybackMode.Always, 2, 2)]
        [InlineData(SubtitlePlaybackMode.Smart, 2, 2)]
        [InlineData(SubtitlePlaybackMode.None, 2, null)]
        public void SetDefaultSubtitleStreamIndex_RememberedSelection_RespectsSubtitleMode(
            SubtitlePlaybackMode mode,
            int rememberedIndex,
            int? expectedIndex)
        {
            _mockUserDataManager
                .Setup(m => m.GetUserData(It.IsAny<User>(), It.IsAny<BaseItem>()))
                .Returns(new UserItemData { Key = "key", SubtitleStreamIndex = rememberedIndex });

            var mediaInfo = new MediaSourceInfo
            {
                MediaStreams = new MediaStream[]
                {
                    new() { Index = 0, Type = MediaStreamType.Video, IsDefault = true },
                    new() { Index = 1, Type = MediaStreamType.Audio, Language = "eng", IsDefault = true },
                    new() { Index = 2, Type = MediaStreamType.Subtitle, Language = "eng", IsDefault = true, IsForced = false },
                    new() { Index = 3, Type = MediaStreamType.Subtitle, Language = "eng", IsDefault = false, IsForced = true }
                }
            };

            _user.SubtitleMode = mode;
            _user.SubtitleLanguagePreference = string.Empty;
            _user.RememberSubtitleSelections = true;
            _user.AudioLanguagePreference = string.Empty;

            _mediaSourceManager.SetDefaultAudioAndSubtitleStreamIndices(_item, mediaInfo, _user);

            Assert.Equal(expectedIndex, mediaInfo.DefaultSubtitleStreamIndex);
        }

        [Fact]
        public void SetDefaultSubtitleStreamIndex_OnlyForcedRemembersFullTrackWithNoForcedStream_SelectsNothing()
        {
            _mockUserDataManager
                .Setup(m => m.GetUserData(It.IsAny<User>(), It.IsAny<BaseItem>()))
                .Returns(new UserItemData { Key = "key", SubtitleStreamIndex = 2 });

            var mediaInfo = new MediaSourceInfo
            {
                MediaStreams = new MediaStream[]
                {
                    new() { Index = 0, Type = MediaStreamType.Video, IsDefault = true },
                    new() { Index = 1, Type = MediaStreamType.Audio, Language = "eng", IsDefault = true },
                    new() { Index = 2, Type = MediaStreamType.Subtitle, Language = "eng", IsDefault = true, IsForced = false }
                }
            };

            _user.SubtitleMode = SubtitlePlaybackMode.OnlyForced;
            _user.SubtitleLanguagePreference = string.Empty;
            _user.RememberSubtitleSelections = true;
            _user.AudioLanguagePreference = string.Empty;

            _mediaSourceManager.SetDefaultAudioAndSubtitleStreamIndices(_item, mediaInfo, _user);

            Assert.Null(mediaInfo.DefaultSubtitleStreamIndex);
        }

        [Fact]
        public void GetStaticMediaSources_PrimaryQueried_DefaultsToMostRecentlyPlayedVersion()
        {
            var (primary, alt1, alt2) = SetupVersionGroup();
            SetupUserDataBatch(new Dictionary<Guid, UserItemData>
            {
                [alt1.Id] = new UserItemData { Key = "alt1", PlaybackPositionTicks = 10, LastPlayedDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) },
                [alt2.Id] = new UserItemData { Key = "alt2", PlaybackPositionTicks = 20, LastPlayedDate = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc) }
            });

            var sources = _mediaSourceManager.GetStaticMediaSources(primary, false, _user);

            // The most recently played version is the default source, so resuming plays the right file.
            // Per-user positions live in each version's UserData, not on the source.
            Assert.Equal(alt2.Id.ToString("N"), sources[0].Id);
        }

        [Fact]
        public void GetStaticMediaSources_AlternateQueried_KeepsOwnSourceFirst()
        {
            var (primary, alt1, alt2) = SetupVersionGroup();
            SetupUserDataBatch(new Dictionary<Guid, UserItemData>
            {
                [alt2.Id] = new UserItemData { Key = "alt2", PlaybackPositionTicks = 20, LastPlayedDate = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc) }
            });

            var sources = _mediaSourceManager.GetStaticMediaSources(alt1, false, _user);

            // An explicitly opened version keeps its own source first, even when a sibling was
            // played more recently.
            Assert.Equal(alt1.Id.ToString("N"), sources[0].Id);
            Assert.Equal(3, sources.Count);
        }

        [Fact]
        public void GetStaticMediaSources_NoProgress_KeepsQueriedItemFirst()
        {
            var (primary, _, _) = SetupVersionGroup();
            SetupUserDataBatch([]);

            var sources = _mediaSourceManager.GetStaticMediaSources(primary, false, _user);

            Assert.Equal(primary.Id.ToString("N"), sources[0].Id);
        }

        [Fact]
        public void GetStaticMediaSources_ItemWithoutMediaSources_ThrowsArgumentException()
        {
            // A container queued by mistake is a bad request, not a server fault.
            Assert.Throws<ArgumentException>(
                () => _mediaSourceManager.GetStaticMediaSources(new MusicArtist { Id = Guid.NewGuid() }, false, _user));
        }

        [Fact]
        public void GetStaticMediaSources_NoUser_DoesNotTouchUserData()
        {
            var (primary, _, _) = SetupVersionGroup();

            var sources = _mediaSourceManager.GetStaticMediaSources(primary, false);

            Assert.Equal(primary.Id.ToString("N"), sources[0].Id);
            _mockUserDataManager.Verify(x => x.GetUserDataBatch(It.IsAny<IReadOnlyList<BaseItem>>(), It.IsAny<User>()), Times.Never);
        }

        private void SetupUserDataBatch(Dictionary<Guid, UserItemData> userData)
        {
            _mockUserDataManager
                .Setup(x => x.GetUserDataBatch(It.IsAny<IReadOnlyList<BaseItem>>(), It.IsAny<User>()))
                .Returns((IReadOnlyList<BaseItem> items, User _) => items
                    .Where(i => userData.ContainsKey(i.Id))
                    .ToDictionary(i => i.Id, i => userData[i.Id]));
        }

        private static (Video Primary, Video Alt1, Video Alt2) SetupVersionGroup()
        {
            var primary = new Video { Id = Guid.NewGuid(), Path = "/Movies/Movie/Movie.mkv" };
            var alt1 = new Video { Id = Guid.NewGuid(), Path = "/Movies/Movie/Movie - 1080p.mkv", PrimaryVersionId = primary.Id };
            var alt2 = new Video { Id = Guid.NewGuid(), Path = "/Movies/Movie/Movie - 4K.mkv", PrimaryVersionId = primary.Id };

            // BaseItem.GetMediaSources runs against the static service locators.
            var mediaSourceManager = new Mock<IMediaSourceManager>();
            mediaSourceManager.Setup(x => x.GetPathProtocol(It.IsAny<string>())).Returns(MediaProtocol.File);
            mediaSourceManager.Setup(x => x.GetMediaStreams(It.IsAny<Guid>())).Returns(new List<MediaStream>());
            mediaSourceManager.Setup(x => x.GetMediaAttachments(It.IsAny<Guid>())).Returns(new List<MediaAttachment>());

            var segmentManager = new Mock<IMediaSegmentManager>();
            segmentManager.Setup(x => x.IsTypeSupported(It.IsAny<BaseItem>())).Returns(false);

            var libraryManager = new Mock<ILibraryManager>();
            libraryManager.Setup(x => x.GetLinkedAlternateVersions(It.IsAny<Video>())).Returns(Array.Empty<Video>());
            libraryManager.Setup(x => x.GetLocalAlternateVersionIds(primary)).Returns(new[] { alt1.Id, alt2.Id });
            libraryManager.Setup(x => x.GetLocalAlternateVersionIds(alt1)).Returns(Array.Empty<Guid>());
            libraryManager.Setup(x => x.GetLocalAlternateVersionIds(alt2)).Returns(Array.Empty<Guid>());
            libraryManager.Setup(x => x.GetItemById(primary.Id)).Returns(primary);
            libraryManager.Setup(x => x.GetItemById(alt1.Id)).Returns(alt1);
            libraryManager.Setup(x => x.GetItemById(alt2.Id)).Returns(alt2);

            var recordingsManager = new Mock<IRecordingsManager>();
            recordingsManager.Setup(x => x.GetActiveRecordingInfo(It.IsAny<string>())).Returns((ActiveRecordingInfo?)null);

            BaseItem.MediaSegmentManager = segmentManager.Object;
            BaseItem.MediaSourceManager = mediaSourceManager.Object;
            BaseItem.LibraryManager = libraryManager.Object;
            Video.RecordingsManager = recordingsManager.Object;

            return (primary, alt1, alt2);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        public async Task ReplaceLivePlayback_ReleasesOlderOpenAndKeepsOtherConsumers(bool firstPlaybackStarted, bool hasOtherConsumers)
        {
            var (liveStream, openToken) = CreateSharedLiveStream();
            await using var sessions = CreateSessionManager();
            var client = await sessions.LogSessionActivity("Test Client", "1.0.0", "device-a", "Device A", "127.0.0.1", null);
            var id = await OpenLiveStream(openToken, client.Id, "play-a");
            Assert.Equal(id, await OpenLiveStream(openToken, client.Id, "play-b"));

            var otherClient = await sessions.LogSessionActivity("Test Client", "1.0.0", "device-b", "Device B", "127.0.0.1", null);
            if (hasOtherConsumers)
            {
                Assert.Equal(id, await OpenLiveStream(openToken, otherClient.Id, "other-viewer"));
                Assert.Equal(id, await OpenLiveStream(openToken, null, null)); // Recording.
                await sessions.OnPlaybackStart(new PlaybackStartInfo { LiveStreamId = id, SessionId = otherClient.Id, PlaySessionId = "other-viewer" });
            }

            if (firstPlaybackStarted)
            {
                await sessions.OnPlaybackStart(new PlaybackStartInfo { LiveStreamId = id, SessionId = client.Id, PlaySessionId = "play-a" });
            }

            var otherCount = hasOtherConsumers ? 2 : 0;
            Assert.Equal(otherCount + 2, liveStream.Object.ConsumerCount);
            await sessions.OnPlaybackStart(new PlaybackStartInfo { LiveStreamId = id, SessionId = client.Id, PlaySessionId = "play-b" });
            Assert.Equal(otherCount + 1, liveStream.Object.ConsumerCount);

            // A late stop, progress report, or transcode timer for A must leave B open.
            await sessions.OnPlaybackStopped(new PlaybackStopInfo { LiveStreamId = id, SessionId = client.Id, PlaySessionId = "play-a" });
            await sessions.OnPlaybackProgress(new PlaybackProgressInfo { LiveStreamId = id, SessionId = client.Id, PlaySessionId = "play-a" });
            await sessions.CloseLiveStreamIfNeededAsync(id, "play-a");
            Assert.Equal(otherCount + 1, liveStream.Object.ConsumerCount);
            liveStream.Verify(s => s.Close(), Times.Never);

            await sessions.OnPlaybackStopped(new PlaybackStopInfo { LiveStreamId = id, SessionId = client.Id, PlaySessionId = "play-b" });
            await sessions.OnPlaybackStopped(new PlaybackStopInfo { LiveStreamId = id, SessionId = client.Id, PlaySessionId = "play-b" });
            Assert.Equal(otherCount, liveStream.Object.ConsumerCount);
            if (hasOtherConsumers)
            {
                liveStream.Verify(s => s.Close(), Times.Never);
                await sessions.OnPlaybackStopped(new PlaybackStopInfo { LiveStreamId = id, SessionId = otherClient.Id, PlaySessionId = "other-viewer" });
                Assert.Equal(1, liveStream.Object.ConsumerCount);
                await _mediaSourceManager.CloseLiveStream(id); // Recording completes.
            }

            Assert.Equal(0, liveStream.Object.ConsumerCount);
            liveStream.Verify(s => s.Close(), Times.Once);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task StopMappedPlayback_SharingTrackedStream_ReleasesOnlyMappedConsumer(bool transcodeTimeout)
        {
            var (liveStream, openToken) = CreateSharedLiveStream();
            await using var sessions = CreateSessionManager();
            var tracked = await sessions.LogSessionActivity("Test Client", "1.0.0", "tracked", "Tracked device", "127.0.0.1", null);
            var mapped = await sessions.LogSessionActivity("Test Client", "1.0.0", "mapped", "Mapped device", "127.0.0.1", null);
            var id = await OpenLiveStream(openToken, tracked.Id, "tracked-play");
            Assert.Equal(id, await OpenLiveStream(openToken, null, null));

            await sessions.OnPlaybackStart(new PlaybackStartInfo { LiveStreamId = id, SessionId = tracked.Id, PlaySessionId = "tracked-play" });
            await sessions.OnPlaybackStart(new PlaybackStartInfo { LiveStreamId = id, SessionId = mapped.Id, PlaySessionId = "mapped-play" });
            Assert.Equal(2, liveStream.Object.ConsumerCount);

            var mappedStop = new PlaybackStopInfo { LiveStreamId = id, SessionId = mapped.Id, PlaySessionId = "mapped-play" };
            if (transcodeTimeout)
            {
                await sessions.CloseLiveStreamIfNeededAsync(id, null, "mapped-play");
            }
            else
            {
                await sessions.OnPlaybackStopped(mappedStop);
            }

            Assert.Equal(1, liveStream.Object.ConsumerCount);
            await sessions.OnPlaybackStopped(mappedStop);
            await _mediaSourceManager.CloseLiveStream(id);
            Assert.Equal(1, liveStream.Object.ConsumerCount);
            liveStream.Verify(s => s.Close(), Times.Never);

            await sessions.OnPlaybackStopped(new PlaybackStopInfo { LiveStreamId = id, SessionId = tracked.Id, PlaySessionId = "tracked-play" });
            Assert.Equal(0, liveStream.Object.ConsumerCount);
            liveStream.Verify(s => s.Close(), Times.Once);
        }

        [Fact]
        public async Task ReplaceLivePlayback_ReusingConsumer_TransfersOwnershipWithoutOpeningAgain()
        {
            var (liveStream, openToken) = CreateSharedLiveStream();
            var id = await OpenLiveStream(openToken, "device-a", "play-a");
            Assert.True(await _mediaSourceManager.ActivateLiveStreamPlayback(id, "device-a", "play-a"));

            await _mediaSourceManager.RegisterLiveStreamPlaybackReuse(id, "device-a", "fallback");
            Assert.True(await _mediaSourceManager.ActivateLiveStreamPlayback(id, "device-a", "fallback"));
            Assert.Equal(LiveStreamCloseResult.NoMatchingPlayback, await _mediaSourceManager.CloseLiveStreamPlayback(id, "device-a", "play-a"));
            Assert.Equal(1, liveStream.Object.ConsumerCount);

            Assert.Equal(LiveStreamCloseResult.ReleasedPlayback, await _mediaSourceManager.CloseLiveStreamPlayback(id, "device-a", "fallback"));
            Assert.Equal(0, liveStream.Object.ConsumerCount);
            liveStream.Verify(s => s.Close(), Times.Once);
        }

        [Theory]
        [InlineData("pending", true)]
        [InlineData("playing", false)]
        [InlineData("other-client", false)]
        [InlineData("shared-with-viewer", false)]
        [InlineData("shared-with-recording", false)]
        [InlineData("same-channel", false)]
        [InlineData("different-tuner", false)]
        public async Task OpenLiveStream_AtM3UTunerLimit_ReleasesOnlyExclusivePendingStream(string existingPlayback, bool canSwitch)
        {
            var firstChannel = Guid.NewGuid();
            var nextChannel = existingPlayback == "same-channel" ? firstChannel : Guid.NewGuid();
            var first = new Mock<ILiveStream>();
            first.SetupGet(s => s.TunerHostId).Returns("tuner-a");
            first.SetupProperty(s => s.ConsumerCount, 0);
            first.SetupProperty(s => s.MediaSource, new MediaSourceInfo { LiveStreamId = "first", SupportsProbing = false });
            var closed = false;
            first.Setup(s => s.Close()).Callback(() => closed = true).Returns(Task.CompletedTask);

            var next = new Mock<ILiveStream>();
            next.SetupProperty(s => s.ConsumerCount, 1);
            next.SetupProperty(s => s.MediaSource, new MediaSourceInfo { LiveStreamId = "next", SupportsProbing = false });
            var provider = new Mock<IMediaSourceProvider>();
            provider.Setup(p => p.OpenMediaSource("first", It.IsAny<List<ILiveStream>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() =>
                {
                    first.Object.ConsumerCount++;
                    return first.Object;
                });
            var requestedTuner = existingPlayback == "different-tuner" ? "tuner-b" : "tuner-a";
            provider.Setup(p => p.OpenMediaSource("next", It.IsAny<List<ILiveStream>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string _, List<ILiveStream> streams, CancellationToken _) =>
                {
                    if (streams.Contains(first.Object))
                    {
                        throw new M3UTunerLimitException([requestedTuner]);
                    }

                    Assert.True(closed);
                    return next.Object;
                });

            _mediaSourceManager.AddParts([provider.Object]);
            var prefix = provider.Object.GetType().FullName!.GetMD5().ToString("N", CultureInfo.InvariantCulture);
            var owner = existingPlayback == "other-client" ? "device-b" : "device-a";
            var firstId = await OpenLiveStream(prefix + "_first", owner, "first-play", firstChannel);
            if (existingPlayback == "playing")
            {
                Assert.True(await _mediaSourceManager.ActivateLiveStreamPlayback(firstId, owner, "first-play"));
            }
            else if (existingPlayback == "shared-with-viewer")
            {
                Assert.Equal(firstId, await OpenLiveStream(prefix + "_first", "device-b", "viewer", firstChannel));
            }
            else if (existingPlayback == "shared-with-recording")
            {
                Assert.Equal(firstId, await OpenLiveStream(prefix + "_first", null, null, firstChannel));
            }

            if (canSwitch)
            {
                // More than one pending reservation can share the sole tuner slot.
                Assert.Equal(firstId, await OpenLiveStream(prefix + "_first", owner, "second-pending-play", firstChannel));
                var nextId = await OpenLiveStream(prefix + "_next", "device-a", "next-play", nextChannel);
                Assert.NotEqual(firstId, nextId);
                Assert.Equal(0, first.Object.ConsumerCount);
                first.Verify(s => s.Close(), Times.Once);
                Assert.Equal(LiveStreamCloseResult.Untracked, await _mediaSourceManager.CloseLiveStreamPlayback(firstId, owner, "first-play"));
                Assert.Equal(1, next.Object.ConsumerCount);
            }
            else
            {
                var count = first.Object.ConsumerCount;
                await Assert.ThrowsAsync<M3UTunerLimitException>(
                    () => OpenLiveStream(prefix + "_next", "device-a", "next-play", nextChannel));
                Assert.Equal(count, first.Object.ConsumerCount);
                first.Verify(s => s.Close(), Times.Never);
            }

            provider.Verify(
                p => p.OpenMediaSource("next", It.IsAny<List<ILiveStream>>(), It.IsAny<CancellationToken>()),
                canSwitch ? Times.Exactly(2) : Times.Once());
        }

        private (Mock<ILiveStream> Stream, string OpenToken) CreateSharedLiveStream()
        {
            var liveStream = new Mock<ILiveStream>();
            liveStream.SetupProperty(s => s.ConsumerCount, 0);
            liveStream.SetupProperty(s => s.MediaSource, new MediaSourceInfo { LiveStreamId = "stream", SupportsProbing = false });
            liveStream.Setup(s => s.Close()).Returns(Task.CompletedTask);

            var provider = new Mock<IMediaSourceProvider>();
            provider
                .Setup(p => p.OpenMediaSource(It.IsAny<string>(), It.IsAny<List<ILiveStream>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() =>
                {
                    liveStream.Object.ConsumerCount++;
                    return liveStream.Object;
                });
            _mediaSourceManager.AddParts([provider.Object]);
            var prefix = provider.Object.GetType().FullName!.GetMD5().ToString("N", CultureInfo.InvariantCulture);
            return (liveStream, prefix + "_channel");
        }

        private async Task<string> OpenLiveStream(string token, string? clientSessionId, string? playSessionId, Guid itemId = default)
        {
            var request = new LiveStreamRequest { OpenToken = token, ClientSessionId = clientSessionId, PlaySessionId = playSessionId, ItemId = itemId };
            var result = await _mediaSourceManager.OpenLiveStream(request, CancellationToken.None);
            return result.MediaSource.LiveStreamId!;
        }

        private Emby.Server.Implementations.Session.SessionManager CreateSessionManager()
            => new(
                NullLogger<Emby.Server.Implementations.Session.SessionManager>.Instance,
                Mock.Of<IEventManager>(),
                _mockUserDataManager.Object,
                Mock.Of<IServerConfigurationManager>(c => c.Configuration == new ServerConfiguration()),
                Mock.Of<ILibraryManager>(),
                Mock.Of<IUserManager>(),
                Mock.Of<IMusicManager>(),
                Mock.Of<IDtoService>(),
                Mock.Of<IImageProcessor>(),
                Mock.Of<IServerApplicationHost>(),
                Mock.Of<IDeviceManager>(),
                _mediaSourceManager,
                Mock.Of<IHostApplicationLifetime>());
    }
}
