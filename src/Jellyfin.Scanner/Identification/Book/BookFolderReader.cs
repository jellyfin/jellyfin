using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Emby.Naming.Audio;
using Emby.Naming.AudioBook;
using Emby.Naming.Common;
using Jellyfin.Extensions;
using Jellyfin.Scanner.Identification.Folders;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.Identification.Book;

/// <summary>
/// Finds out how the files in a folder of a book library belong together.
/// </summary>
internal sealed class BookFolderReader
{
    // A higher number at the start or end of a file name is a year or part of the title.
    private const int MaxChapterNumber = 999;

    private readonly FolderCache<BookFolder> _cache = new();
    private readonly NamingOptions _namingOptions;
    private readonly FolderReader _folders;

    /// <summary>
    /// Initializes a new instance of the <see cref="BookFolderReader"/> class.
    /// </summary>
    /// <param name="namingOptions">The naming options.</param>
    /// <param name="folders">The folder reader.</param>
    public BookFolderReader(NamingOptions namingOptions, FolderReader folders)
    {
        _namingOptions = namingOptions;
        _folders = folders;
    }

    /// <summary>
    /// Checks whether a file is a book or comic.
    /// </summary>
    /// <param name="path">The path of the file.</param>
    /// <returns><c>true</c> if it is.</returns>
    public bool IsBook(string path) => _namingOptions.BookFileExtensions.Contains(Path.GetExtension(path.AsSpan()), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Checks whether a file is audio.
    /// </summary>
    /// <param name="path">The path of the file.</param>
    /// <returns><c>true</c> if it is.</returns>
    public bool IsAudio(string path) => AudioFileParser.IsAudioFile(path, _namingOptions);

    /// <summary>
    /// Reads a folder.
    /// </summary>
    /// <param name="path">The path of the folder.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The books in it.</returns>
    public BookFolder Read(string path, ScanContext context)
        => _cache.GetOrCreate(context, path, () => Create(_folders.Read(path, context)));

    // Gets the chapter numbers, or nothing if the files are not the chapters of one book. The parser finds numbers in
    // titles as well, such as "Catch 22" and "Fahrenheit 451", so a single one proves nothing, and a number at the end of
    // the name only counts if the files have the same name otherwise.
    private static Dictionary<string, int> GetChapterNumbers(IReadOnlyList<AudioBookFileInfo> files)
    {
        var chapters = files.Where(f => f.ChapterNumber <= MaxChapterNumber).ToDictionary(f => f.Path, f => f.ChapterNumber!.Value, StringComparer.Ordinal);
        if (chapters.Count > 1)
        {
            return chapters;
        }

        var parts = files.Where(f => f.PartNumber <= MaxChapterNumber).ToDictionary(f => f.Path, f => f.PartNumber!.Value, StringComparer.Ordinal);
        var names = parts.Keys.Select(p => Path.GetFileNameWithoutExtension(p).TrimEnd("0123456789".ToCharArray()));
        return parts.Count > 1 && names.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1 ? parts : [];
    }

    // Without chapters a number is part of the title, and "Ward 22" is no other version of "Room 22".
    private static bool IsSameBook(AudioBookFileInfo first, AudioBookFileInfo second)
        => (first.ChapterNumber ?? first.PartNumber) is null
            || string.Equals(Path.GetFileNameWithoutExtension(first.Path), Path.GetFileNameWithoutExtension(second.Path), StringComparison.OrdinalIgnoreCase);

    private BookFolder Create(FolderListing folder)
    {
        var audioFiles = folder.Files.Where(f => IsAudio(f.FullName)).ToList();
        var audioBook = new AudioBookListResolver(_namingOptions)
            .Resolve(audioFiles.Select(f => new FileSystemMetadata { FullName = f.FullName }))
            .FirstOrDefault();

        IReadOnlyList<AudioBookFileInfo> mainFiles = audioBook?.Files ?? [];
        var chapterNumbers = GetChapterNumbers(mainFiles);
        var hasChapters = chapterNumbers.Count > 0;
        if (mainFiles.Count > 1 && !hasChapters)
        {
            // Separate books.
            mainFiles = [];
        }

        var alternateVersions = mainFiles.ToDictionary(
            f => f.Path,
            f => (IReadOnlyList<string>)audioBook!.AlternateVersions
                .Where(a => a.ChapterNumber == f.ChapterNumber && a.PartNumber == f.PartNumber && (hasChapters || IsSameBook(a, f)))
                .Select(a => a.Path)
                .ToArray(),
            StringComparer.Ordinal);

        var audioBookCount = audioFiles.Count - alternateVersions.Values.Sum(a => a.Count);
        var holdsSingleBook = folder.Subfolders.Count == 0 && audioBookCount <= 1 && folder.Files.Count(f => IsBook(f.FullName)) <= 1;

        return new BookFolder(hasChapters, holdsSingleBook, alternateVersions, chapterNumbers);
    }
}
