using System;
using System.Collections.Generic;

namespace Jellyfin.Scanner.FileScan.Delta;

/// <summary>
/// What the database knows about a media file.
/// </summary>
/// <param name="ItemId">The ID of the item.</param>
/// <param name="Path">The absolute path.</param>
/// <param name="Size">The size in bytes, or <c>null</c> if it was never recorded.</param>
/// <param name="DateModifiedUtc">The last modification time, in UTC.</param>
/// <param name="IsDirectory">Whether the path is a folder that represents one media item.</param>
/// <param name="ExternalFilePaths">The external subtitle files of a video or lyrics files of a song.</param>
internal sealed record KnownFile(
    Guid ItemId,
    string Path,
    long? Size,
    DateTime DateModifiedUtc,
    bool IsDirectory,
    IReadOnlyList<string> ExternalFilePaths);
