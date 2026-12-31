using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Emby.Naming.Book;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Identification.Folders;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identification.Book;

/// <summary>
/// Identifies books and comics.
/// </summary>
internal sealed class BookClassifier : IFileClassificationProvider
{
    private readonly BookFolderReader _books;
    private readonly FolderChainReader _folderChain;

    /// <summary>
    /// Initializes a new instance of the <see cref="BookClassifier"/> class.
    /// </summary>
    /// <param name="books">The book folder reader.</param>
    /// <param name="folderChain">The folder chain reader.</param>
    public BookClassifier(BookFolderReader books, FolderChainReader folderChain)
    {
        _books = books;
        _folderChain = folderChain;
    }

    /// <inheritdoc />
    public string Name => "Book";

    /// <inheritdoc />
    public int Order => 50;

    /// <inheritdoc />
    public bool CanClassify(ScannedFile file, ScanContext context)
        => context.CollectionType == CollectionType.books && !file.IsDirectory && _books.IsBook(file.Path);

    /// <inheritdoc />
    public ValueTask<IdentificationResult?> ClassifyAsync(ScannedFile file, ScanContext context, CancellationToken cancellationToken)
    {
        var folders = _folderChain.GetFolders(file, context);
        var folder = folders.Count > 0 ? folders[^1] : null;

        // The folder is usually named better than the only file in it.
        var isFolderNamedAfterBook = folder is { Kind: null };
        var parsed = BookFileNameParser.Parse(isFolderNamedAfterBook ? folder!.Name : Path.GetFileNameWithoutExtension(file.Path));

        return ValueTask.FromResult<IdentificationResult?>(new IdentificationResult
        {
            File = file,
            Candidates =
            [
                new IdentificationCandidate
                {
                    Kind = MediaKind.Book,
                    Info = new ParsedMediaInfo
                    {
                        Name = string.IsNullOrEmpty(parsed.Name) && isFolderNamedAfterBook ? folder!.Name : parsed.Name,
                        Year = parsed.Year,
                        IndexNumber = parsed.Index,
                        ParentIndexNumber = parsed.ParentIndex,
                        SeriesName = parsed.SeriesName ?? (isFolderNamedAfterBook ? null : folder?.Name)
                    },
                    Containers = folders.GetContainers()
                }
            ]
        });
    }
}
