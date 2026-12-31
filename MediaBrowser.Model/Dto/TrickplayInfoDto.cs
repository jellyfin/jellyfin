using System;
using Jellyfin.Database.Implementations.Entities;

namespace MediaBrowser.Model.Dto;

/// <summary>
/// The trick play API model.
/// </summary>
public record TrickplayInfoDto
{
    /// <summary>
    /// Initializes a new instance of the <see cref="TrickplayInfoDto"/> class.
    /// </summary>
    /// <remarks>
    /// Required to deserialize the DTO: the other constructor takes a <see cref="TrickplayInfo"/>
    /// that no property binds to.
    /// </remarks>
    public TrickplayInfoDto()
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TrickplayInfoDto"/> class.
    /// </summary>
    /// <param name="info">The trick play info.</param>
    public TrickplayInfoDto(TrickplayInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);

        Width = info.Width;
        Height = info.Height;
        TileWidth = info.TileWidth;
        TileHeight = info.TileHeight;
        ThumbnailCount = info.ThumbnailCount;
        Interval = info.Interval;
        Bandwidth = info.Bandwidth;
    }

    /// <summary>
    /// Gets the width of an individual thumbnail.
    /// </summary>
    public int Width { get; init; }

    /// <summary>
    /// Gets the height of an individual thumbnail.
    /// </summary>
    public int Height { get; init; }

    /// <summary>
    /// Gets the amount of thumbnails per row.
    /// </summary>
    public int TileWidth { get; init; }

    /// <summary>
    /// Gets the amount of thumbnails per column.
    /// </summary>
    public int TileHeight { get; init; }

    /// <summary>
    /// Gets the total amount of non-black thumbnails.
    /// </summary>
    public int ThumbnailCount { get; init; }

    /// <summary>
    /// Gets the interval in milliseconds between each trick play thumbnail.
    /// </summary>
    public int Interval { get; init; }

    /// <summary>
    /// Gets the peak bandwidth usage in bits per second.
    /// </summary>
    public int Bandwidth { get; init; }
}
