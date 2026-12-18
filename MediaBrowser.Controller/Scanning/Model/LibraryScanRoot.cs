using System;
using Jellyfin.Data.Enums;
using MediaBrowser.Model.Configuration;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// One physical path of a library, as handed to <see cref="IFileScanProvider"/>s.
/// </summary>
public sealed record LibraryScanRoot
{
    /// <summary>
    /// Gets the ID of the library (the <c>CollectionFolder</c>) this root belongs to.
    /// </summary>
    public required Guid LibraryId { get; init; }

    /// <summary>
    /// Gets the absolute path of the root.
    /// </summary>
    public required string Path { get; init; }

    /// <summary>
    /// Gets the content type configured for the library, if any. Classifiers use it as a hint only.
    /// </summary>
    public CollectionType? CollectionType { get; init; }

    /// <summary>
    /// Gets the library options.
    /// </summary>
    public required LibraryOptions LibraryOptions { get; init; }
}
