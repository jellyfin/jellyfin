using System.Collections.Generic;

namespace Jellyfin.Scanner.Identification.Book;

/// <summary>
/// The books and audiobooks in a folder.
/// </summary>
/// <param name="HasChapters">Whether the audio files are the chapters of one audiobook.</param>
/// <param name="HoldsSingleBook">Whether the folder exists only for the one book in it.</param>
/// <param name="AlternateVersions">The audio files that another one exists for in a different format, by the path of
/// the file that represents them.</param>
/// <param name="ChapterNumbers">The numbers of the chapters by path, if <paramref name="HasChapters"/> is set and they tell the order.</param>
internal sealed record BookFolder(
    bool HasChapters,
    bool HoldsSingleBook,
    IReadOnlyDictionary<string, IReadOnlyList<string>> AlternateVersions,
    IReadOnlyDictionary<string, int> ChapterNumbers);
