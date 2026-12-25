using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using Jellyfin.Extensions.Json.Converters;

namespace Jellyfin.Api.Models.VideoDtos;

/// <summary>
/// Merge video versions dto.
/// </summary>
public class MergeVersionsDto
{
    /// <summary>
    /// Gets or sets the ids of the videos to merge.
    /// </summary>
    [JsonConverter(typeof(JsonCommaDelimitedCollectionConverterFactory))]
    public IReadOnlyList<Guid>? Ids { get; set; }
}
