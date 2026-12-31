using System;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.MediaInfo;

namespace MediaBrowser.Controller.Streaming;

/// <summary>
/// A cached PlaybackInfo response with the requesting user and device profile.
/// </summary>
/// <param name="UserId">The ID of the user who requested the PlaybackInfo or <see cref="Guid.Empty"/> when there is none.</param>
/// <param name="PlaybackInfo">The PlaybackInfo response.</param>
/// <param name="DeviceProfile">The device profile of the request.</param>
public sealed record StreamCacheData(Guid UserId, PlaybackInfoResponse PlaybackInfo, DeviceProfile DeviceProfile);
