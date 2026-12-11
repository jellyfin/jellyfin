using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using Jellyfin.Extensions.Json.Converters;

namespace Jellyfin.Api.Models.CollectionDtos;

/// <summary>
/// Collection items dto, used to add items to or remove items from a collection.
/// </summary>
public class CollectionItemsDto
{
    /// <summary>
    /// Gets or sets the item ids.
    /// </summary>
    [JsonConverter(typeof(JsonCommaDelimitedCollectionConverterFactory))]
    public IReadOnlyList<Guid>? Ids { get; set; }
}
