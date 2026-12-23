using System.Collections.Generic;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Scanner.Identification.Video;

/// <summary>
/// A video that becomes one item, with all files that belong to it.
/// </summary>
/// <param name="Path">The path of the first part of the primary version.</param>
/// <param name="Name">The name.</param>
internal sealed record VideoItem(string Path, string Name)
{
    /// <summary>
    /// Gets a value indicating whether <see cref="Path"/> is a folder, which is the case for discs.
    /// </summary>
    public bool IsDirectory { get; init; }

    /// <summary>
    /// Gets a value indicating whether the folder of the video exists only for it, so that it is no container.
    /// </summary>
    public bool HasOwnFolder { get; init; }

    /// <summary>
    /// Gets a value indicating whether there is no other media in the folder of the video or below it. The folder can still be a container,
    /// because it has a subfolder.
    /// </summary>
    public bool IsAlone { get; init; }

    /// <summary>
    /// Gets the production year.
    /// </summary>
    public int? Year { get; init; }

    /// <summary>
    /// Gets the 3D format.
    /// </summary>
    public Video3DFormat? Video3DFormat { get; init; }

    /// <summary>
    /// Gets a value indicating whether the video is a stub.
    /// </summary>
    public bool IsStub { get; init; }

    /// <summary>
    /// Gets the stub type.
    /// </summary>
    public string? StubType { get; init; }

    /// <summary>
    /// Gets the further parts of a stacked video.
    /// </summary>
    public IReadOnlyList<string> AdditionalParts { get; init; } = [];

    /// <summary>
    /// Gets the other versions.
    /// </summary>
    public IReadOnlyList<string> AlternateVersions { get; init; } = [];

    /// <summary>
    /// Gets what is known about the further parts and the other versions.
    /// </summary>
    public IReadOnlyList<ParsedVideoFile> OtherFiles { get; init; } = [];

    /// <summary>
    /// Converts what is known about the video.
    /// </summary>
    /// <returns>The parsed fields.</returns>
    public ParsedMediaInfo ToInfo()
        => new()
        {
            Name = Name,
            Year = Year,
            Video3DFormat = Video3DFormat,
            IsStub = IsStub,
            StubType = StubType,
            IsAloneInFolder = IsAlone,
            AdditionalParts = AdditionalParts,
            AlternateVersions = AlternateVersions,
            OtherFiles = OtherFiles
        };
}
