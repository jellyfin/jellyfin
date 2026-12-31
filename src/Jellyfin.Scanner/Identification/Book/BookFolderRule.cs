using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Identification.Folders;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identification.Book;

/// <summary>
/// Recognises folders that exist only for the book in them, and audiobooks made of several files or discs.
/// </summary>
internal sealed partial class BookFolderRule : IFolderRule
{
    private readonly BookFolderReader _books;
    private readonly FolderReader _folders;

    /// <summary>
    /// Initializes a new instance of the <see cref="BookFolderRule"/> class.
    /// </summary>
    /// <param name="books">The book folder reader.</param>
    /// <param name="folders">The folder reader.</param>
    public BookFolderRule(BookFolderReader books, FolderReader folders)
    {
        _books = books;
        _folders = folders;
    }

    /// <inheritdoc />
    public int Order => 40;

    /// <inheritdoc />
    public LibraryFolder? Classify(
        FolderListing folder,
        IReadOnlyList<LibraryFolder> parents,
        IReadOnlyList<string> metadataPaths,
        ScanContext context)
    {
        if (context.CollectionType != CollectionType.books)
        {
            return null;
        }

        if (parents is [.., { Kind: ContainerKind.AudioBook }] && GetDiscNumber(folder.Name) is { } number)
        {
            return new LibraryFolder(folder.Path, null) { Number = number };
        }

        var content = _books.Read(folder.Path, context);
        if (content.HasChapters || IsOnSeveralDiscs(folder, context))
        {
            return new LibraryFolder(folder.Path, ContainerKind.AudioBook);
        }

        return content.HoldsSingleBook ? new LibraryFolder(folder.Path, null) : null;
    }

    private static int? GetDiscNumber(string folderName)
        => DiscRegex().Match(folderName) is { Success: true } match
            && int.TryParse(match.Groups["number"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                ? number
                : null;

    // "Part" and "Volume" are left out on purpose, these are often books of their own.
    [GeneratedRegex(@"^\s*(cd|dis[ck])[\s._-]*(?<number>[0-9]+)\s*$", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture)]
    private static partial Regex DiscRegex();

    private bool IsOnSeveralDiscs(FolderListing folder, ScanContext context)
    {
        if (folder.Files.Any(f => _books.IsAudio(f.FullName)))
        {
            return false;
        }

        var foldersWithAudio = folder.Subfolders
            .Where(f => _folders.ReadNeighbour(f.FullName, context).Files.Any(a => _books.IsAudio(a.FullName)))
            .ToList();
        return foldersWithAudio.Count > 1 && foldersWithAudio.All(f => GetDiscNumber(f.Name) is not null);
    }
}
