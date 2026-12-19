using System;
using System.Collections.Generic;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// What the database knows about a media file.
/// </summary>
/// <param name="ItemId">The ID of the item.</param>
/// <param name="Path">The absolute path.</param>
/// <param name="Size">The size in bytes, or <c>null</c> if it was never recorded.</param>
/// <param name="DateModifiedUtc">The last modification time, in UTC.</param>
/// <param name="ExternalFilePaths">The external subtitle files of a video or lyrics files of a song.</param>
public sealed record KnownFile(
    Guid ItemId,
    string Path,
    long? Size,
    DateTime DateModifiedUtc,
    IReadOnlyList<string> ExternalFilePaths);
