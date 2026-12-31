using System;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// What a stage has read from a file, for whoever needs the same file next in this scan.
/// </summary>
/// <param name="Path">The path of the file.</param>
/// <param name="LastModifiedUtc">When the file was changed last, in UTC, according to the listing of its folder.</param>
/// <param name="LibraryId">The ID of the library that the file is in.</param>
/// <param name="Value">The content, such as the text of an NFO file.</param>
/// <param name="Size">About how many bytes the content takes in memory.</param>
public sealed record FileContent(string Path, DateTime LastModifiedUtc, Guid LibraryId, object Value, long Size);
