using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using Jellyfin.Extensions.Json.Converters;

namespace Jellyfin.Api.Models.LibraryDtos;

/// <summary>
/// Delete items dto.
/// </summary>
public class DeleteItemsDto
{
    /// <summary>
    /// Gets or sets the item ids to delete.
    /// </summary>
    [JsonConverter(typeof(JsonCommaDelimitedCollectionConverterFactory))]
    public IReadOnlyList<Guid>? Ids { get; set; }
}
