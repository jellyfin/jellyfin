using System.Collections.Generic;
using System.Text.Json.Serialization;
using Jellyfin.Extensions.Json.Converters;

namespace Jellyfin.Api.Models.PlaylistDtos;

/// <summary>
/// Remove items from playlist dto.
/// </summary>
public class RemovePlaylistItemsDto
{
    /// <summary>
    /// Gets or sets the playlist entry ids to remove.
    /// </summary>
    [JsonConverter(typeof(JsonCommaDelimitedCollectionConverterFactory))]
    public IReadOnlyList<string>? EntryIds { get; set; }
}
