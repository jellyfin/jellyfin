using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using Jellyfin.Extensions.Json.Converters;

namespace Jellyfin.Api.Models.PlaylistDtos;

/// <summary>
/// Add items to playlist dto.
/// </summary>
public class AddPlaylistItemsDto
{
    /// <summary>
    /// Gets or sets the item ids to add to the playlist.
    /// </summary>
    [JsonConverter(typeof(JsonCommaDelimitedCollectionConverterFactory))]
    public IReadOnlyList<Guid>? Ids { get; set; }

    /// <summary>
    /// Gets or sets the 0-based index where to place the items, or at the end if <c>null</c>.
    /// </summary>
    public int? Position { get; set; }

    /// <summary>
    /// Gets or sets the user id.
    /// </summary>
    public Guid? UserId { get; set; }
}
