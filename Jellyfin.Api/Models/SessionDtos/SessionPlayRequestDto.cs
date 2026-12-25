using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using Jellyfin.Extensions.Json.Converters;
using MediaBrowser.Model.Session;

namespace Jellyfin.Api.Models.SessionDtos;

/// <summary>
/// Session play request dto.
/// </summary>
public class SessionPlayRequestDto
{
    /// <summary>
    /// Gets or sets the type of play command to issue (PlayNow, PlayNext, PlayLast).
    /// Clients who have not yet implemented play next and play last may play now.
    /// </summary>
    public PlayCommand? PlayCommand { get; set; }

    /// <summary>
    /// Gets or sets the ids of the items to play.
    /// </summary>
    [JsonConverter(typeof(JsonCommaDelimitedCollectionConverterFactory))]
    public IReadOnlyList<Guid>? ItemIds { get; set; }

    /// <summary>
    /// Gets or sets the starting position of the first item.
    /// </summary>
    public long? StartPositionTicks { get; set; }

    /// <summary>
    /// Gets or sets the media source id.
    /// </summary>
    public string? MediaSourceId { get; set; }

    /// <summary>
    /// Gets or sets the index of the audio stream to play.
    /// </summary>
    public int? AudioStreamIndex { get; set; }

    /// <summary>
    /// Gets or sets the index of the subtitle stream to play.
    /// </summary>
    public int? SubtitleStreamIndex { get; set; }

    /// <summary>
    /// Gets or sets the start index.
    /// </summary>
    public int? StartIndex { get; set; }
}
