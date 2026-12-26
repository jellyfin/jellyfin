using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identification.Video;

/// <summary>
/// The videos of one folder, with parts and versions put together. Extras and samples are left out.
/// </summary>
internal sealed class VideoFolder
{
    private readonly Dictionary<string, VideoItem> _itemsByPath;
    private readonly IReadOnlySet<string> _samples;

    /// <summary>
    /// Initializes a new instance of the <see cref="VideoFolder"/> class.
    /// </summary>
    /// <param name="kind">The kind of the videos.</param>
    /// <param name="items">The videos.</param>
    /// <param name="samples">The paths of the samples.</param>
    public VideoFolder(MediaKind kind, IReadOnlyList<VideoItem> items, IReadOnlySet<string> samples)
    {
        _samples = samples;
        Kind = kind;
        Items = items;
        _itemsByPath = items.ToDictionary(i => i.Path, StringComparer.Ordinal);
    }

    /// <summary>
    /// Gets the kind of the videos.
    /// </summary>
    public MediaKind Kind { get; }

    /// <summary>
    /// Gets the videos.
    /// </summary>
    public IReadOnlyList<VideoItem> Items { get; }

    /// <summary>
    /// Gets the paths of the samples.
    /// </summary>
    public IReadOnlySet<string> Samples => _samples;

    /// <summary>
    /// Gets the video that the whole folder stands for, if there is one.
    /// </summary>
    public VideoItem? SingleItem => Items is [{ HasOwnFolder: true } item] ? item : null;

    /// <summary>
    /// Finds the video that starts with a file.
    /// </summary>
    /// <param name="path">The path of the file.</param>
    /// <returns>The video, or <c>null</c> if the file is part of another one, or none at all.</returns>
    public VideoItem? Find(string path) => _itemsByPath.GetValueOrDefault(path);

    /// <summary>
    /// Checks whether a file is a sample of one of the videos.
    /// </summary>
    /// <param name="path">The path of the file.</param>
    /// <returns><c>true</c> if it is.</returns>
    public bool IsSample(string path) => _samples.Contains(path);

    /// <summary>
    /// Checks whether a path is a further part of one of the videos.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <returns><c>true</c> if it is.</returns>
    public bool IsAdditionalPart(string path) => Items.Any(i => i.AdditionalParts.Contains(path, StringComparer.Ordinal));
}
