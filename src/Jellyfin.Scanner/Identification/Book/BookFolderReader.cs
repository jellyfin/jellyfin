using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Emby.Naming.AudioBook;
using Emby.Naming.Common;
using Jellyfin.Extensions;
using Jellyfin.Scanner.Identification.Folders;
using Jellyfin.Scanner.Identification.Music;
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

    private static readonly StringComparer _nameComparer = StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.NumericOrdering | CompareOptions.IgnoreCase);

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
    public bool IsAudio(string path) => AudioClassifier.IsAudio(path, _namingOptions);

    /// <summary>
    /// Reads a folder.
    /// </summary>
    /// <param name="path">The path of the folder.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The books in it.</returns>
    public BookFolder Read(string path, ScanContext context)
        => _cache.GetOrCreate(context, path, () => Create(_folders.Read(path, context), context));

    // Gets the chapter numbers, or nothing if the files are not the chapters of one book. The parser finds numbers in
    // titles as well, such as "Catch 22" and "Fahrenheit 451", so a single one proves nothing, and a number at the end of
    // the name only counts if the files have the same name otherwise.
    private static Dictionary<string, int> GetChapterNumbers(IReadOnlyList<AudioBookFileInfo> files)
    {
        var chapters = files.Where(f => f.ChapterNumber <= MaxChapterNumber).ToDictionary(f => f.Path, f => f.ChapterNumber!.Value, StringComparer.Ordinal);
        if (HasSeveralNumbers(chapters))
        {
            return chapters;
        }

        var parts = files.Where(f => f.PartNumber <= MaxChapterNumber).ToDictionary(f => f.Path, f => f.PartNumber!.Value, StringComparer.Ordinal);
        var names = parts.Keys.Select(p => Path.GetFileNameWithoutExtension(p).TrimEnd("0123456789".ToCharArray()));
        return HasSeveralNumbers(parts) && names.Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1 ? parts : [];
    }

    private static bool HasSeveralNumbers(Dictionary<string, int> numbers) => numbers.Values.Distinct().Count() > 1;

    // On each disc, for example. Then the first chapters of all discs would come before the second ones, so only the names tell the order.
    private static bool DoNumbersStartAgain(Dictionary<string, int> numbers)
    {
        var sorted = numbers.OrderBy(n => Path.GetFileName(n.Key), _nameComparer).Select(n => n.Value).ToList();
        return numbers.Values.Distinct().Count() < numbers.Count && sorted.Zip(sorted.Skip(1)).Any(n => n.First > n.Second);
    }

    // Nothing in a folder of extras is a book of its own.
    private bool HasBooksInSubfolders(FolderListing folder, ScanContext context)
        => folder.Subfolders
            .Where(f => !_namingOptions.AllExtrasTypesFolderNames.ContainsKey(f.Name))
            .Select(f => _folders.ReadNeighbour(f.FullName, context))
            .Any(f => f.Files.Any(b => IsBook(b.FullName) || IsAudio(b.FullName)) || HasBooksInSubfolders(f, context));

    private BookFolder Create(FolderListing folder, ScanContext context)
    {
        var audioFiles = folder.Files.Where(f => IsAudio(f.FullName)).ToList();
        var audioBook = new AudioBookListResolver(_namingOptions)
            .Resolve(audioFiles.Select(f => new FileSystemMetadata { FullName = f.FullName }))
            .FirstOrDefault();

        // The parser takes every file for a version of another one that has the same number, or the name of the folder in its name. But only the
        // same name in another format is one. Anything else is a book or a chapter of its own, which nobody would find otherwise.
        var files = audioBook is null
            ? []
            : audioBook.Files.Concat(audioBook.AlternateVersions).GroupBy(f => Path.GetFileNameWithoutExtension(f.Path), StringComparer.OrdinalIgnoreCase).ToList();
        var chapterNumbers = GetChapterNumbers(files.ConvertAll(f => f.First()));
        var hasChapters = chapterNumbers.Count > 0;
        if (files.Count > 1 && !hasChapters)
        {
            // Separate books.
            files = [];
        }

        if (DoNumbersStartAgain(chapterNumbers))
        {
            chapterNumbers = [];
        }

        var alternateVersions = files.ToDictionary(f => f.First().Path, f => (IReadOnlyList<string>)f.Skip(1).Select(v => v.Path).ToArray(), StringComparer.Ordinal);

        var audioBookCount = audioFiles.Count - alternateVersions.Values.Sum(a => a.Count);

        // Any other subfolder, such as one for artwork or the "data" folder of Calibre, belongs to the book.
        var holdsSingleBook = audioBookCount <= 1 && folder.Files.Count(f => IsBook(f.FullName)) <= 1 && !HasBooksInSubfolders(folder, context);

        return new BookFolder(hasChapters, holdsSingleBook, alternateVersions, chapterNumbers);
    }
}
