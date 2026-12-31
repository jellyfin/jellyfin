using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using Jellyfin.Extensions.Json.Converters;

namespace Jellyfin.Api.Models.CollectionDtos;

/// <summary>
/// Create new collection dto.
/// </summary>
public class CreateCollectionDto
{
    /// <summary>
    /// Gets or sets the name of the new collection.
    /// </summary>
    public string? Name { get; set; }

    /// <summary>
    /// Gets or sets item ids to add to the collection.
    /// </summary>
    [JsonConverter(typeof(JsonCommaDelimitedCollectionConverterFactory))]
    public IReadOnlyList<Guid>? Ids { get; set; }

    /// <summary>
    /// Gets or sets the id of the folder to create the collection within.
    /// </summary>
    public Guid? ParentId { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the new collection is locked.
    /// </summary>
    public bool IsLocked { get; set; }
}
