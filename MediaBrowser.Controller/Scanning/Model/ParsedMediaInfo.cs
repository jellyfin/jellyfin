using System;
using System.Collections.Generic;
using MediaBrowser.Model.Entities;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// The fields Stage 2 extracted from the path (through <c>Emby.Naming</c>), sidecar hints or embedded tags.
/// Every field is optional; classifiers fill in what they know.
/// </summary>
public sealed record ParsedMediaInfo
{
    /// <summary>
    /// Gets an empty instance.
    /// </summary>
    public static ParsedMediaInfo Empty { get; } = new();

    /// <summary>
    /// Gets the name or title. Empty for an extra that is named after its owner, because it is then called after its type.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// Gets the production year.
    /// </summary>
    public int? Year { get; init; }

    /// <summary>
    /// Gets the premiere or air date (daily episodes).
    /// </summary>
    public DateTime? PremiereDate { get; init; }

    /// <summary>
    /// Gets the index number: episode number or track number.
    /// </summary>
    public int? IndexNumber { get; init; }

    /// <summary>
    /// Gets the last index number for files that cover a range (multi-episode files).
    /// </summary>
    public int? IndexNumberEnd { get; init; }

    /// <summary>
    /// Gets the parent index number: season number or disc number.
    /// </summary>
    public int? ParentIndexNumber { get; init; }

    /// <summary>
    /// Gets the series name, for episodes and books.
    /// </summary>
    public string? SeriesName { get; init; }

    /// <summary>
    /// Gets the album name, for tracks.
    /// </summary>
    public string? Album { get; init; }

    /// <summary>
    /// Gets the album artists, for tracks.
    /// </summary>
    public IReadOnlyList<string> AlbumArtists { get; init; } = [];

    /// <summary>
    /// Gets the track artists, for tracks.
    /// </summary>
    public IReadOnlyList<string> Artists { get; init; } = [];

    /// <summary>
    /// Gets the extra type, for <see cref="MediaKind.Extra"/>.
    /// </summary>
    public ExtraType? ExtraType { get; init; }

    /// <summary>
    /// Gets the 3D format, if any.
    /// </summary>
    public Video3DFormat? Video3DFormat { get; init; }

    /// <summary>
    /// Gets a value indicating whether the file is a stub, which stands for a disc that is not in the library. A stub
    /// does not need a type.
    /// </summary>
    public bool IsStub { get; init; }

    /// <summary>
    /// Gets the stub type (for example <c>dvd</c>) for disc stub files.
    /// </summary>
    public string? StubType { get; init; }

    /// <summary>
    /// Gets how a video is stored: as a file, the image of a disc or a folder with the content of one. If no classifier sets it, it is
    /// worked out from the path.
    /// </summary>
    public VideoType? VideoType { get; init; }

    /// <summary>
    /// Gets what kind of disc an image is of, if that is known.
    /// </summary>
    public IsoType? IsoType { get; init; }

    /// <summary>
    /// Gets a value indicating whether the file only has the address of the video or song. It is worked out from the path.
    /// </summary>
    public bool IsShortcut { get; init; }

    /// <summary>
    /// Gets a value indicating whether the file is a video without other media in its folder or below it, apart from its own versions,
    /// parts and extras. What is in the folder is then about the video, such as a <c>poster.jpg</c>.
    /// </summary>
    public bool IsAloneInFolder { get; init; }

    /// <summary>
    /// Gets the additional parts of a stacked file, in order. The scanned file is the first part.
    /// </summary>
    public IReadOnlyList<string> AdditionalParts { get; init; } = [];

    /// <summary>
    /// Gets the paths of other versions of the same item (multi-version movies).
    /// </summary>
    public IReadOnlyList<string> AlternateVersions { get; init; } = [];

    /// <summary>
    /// Gets how the files in <see cref="AdditionalParts"/> and <see cref="AlternateVersions"/> are stored. A classifier only has to list
    /// those that it knows something about.
    /// </summary>
    public IReadOnlyList<ParsedVideoFile> OtherFiles { get; init; } = [];

    /// <summary>
    /// Gets the provider IDs found in the path or in sidecar files, keyed by provider name.
    /// </summary>
    public IReadOnlyDictionary<string, string> ProviderIds { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}
