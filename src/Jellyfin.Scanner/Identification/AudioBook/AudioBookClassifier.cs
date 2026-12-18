using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Naming.AudioBook;
using Emby.Naming.Common;
using Jellyfin.Scanner.Identification.Book;
using Jellyfin.Scanner.Identification.Folders;
using Jellyfin.Scanner.Identification.Music;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identification.AudioBook;

/// <summary>
/// Identifies audiobooks. Each chapter file is an item in the container of its book.
/// </summary>
internal sealed class AudioBookClassifier : IFileClassificationProvider
{
    private readonly NamingOptions _namingOptions;
    private readonly AudioBookNameParser _nameParser;
    private readonly BookFolderReader _books;
    private readonly FolderChainReader _folderChain;

    /// <summary>
    /// Initializes a new instance of the <see cref="AudioBookClassifier"/> class.
    /// </summary>
    /// <param name="namingOptions">The naming options.</param>
    /// <param name="books">The book folder reader.</param>
    /// <param name="folderChain">The folder chain reader.</param>
    public AudioBookClassifier(NamingOptions namingOptions, BookFolderReader books, FolderChainReader folderChain)
    {
        _namingOptions = namingOptions;
        _nameParser = new AudioBookNameParser(namingOptions);
        _books = books;
        _folderChain = folderChain;
    }

    /// <inheritdoc />
    public string Name => "Audiobook";

    /// <inheritdoc />
    public int Order => 40;

    /// <inheritdoc />
    public bool CanClassify(ScannedFile file, ScanContext context)
        => AudioClassifier.GetKind(file, context, _namingOptions) == MediaKind.AudioBook;

    /// <inheritdoc />
    public ValueTask<IdentificationResult?> ClassifyAsync(ScannedFile file, ScanContext context, CancellationToken cancellationToken)
        => ValueTask.FromResult<IdentificationResult?>(Classify(file, context));

    private IdentificationResult Classify(ScannedFile file, ScanContext context)
    {
        var folders = _folderChain.GetFolders(file, context);
        var folder = folders.Count > 0 ? folders[^1] : null;
        IReadOnlyList<string> alternateVersions = [];
        int? chapterNumber = null;

        // In the library root, the files are books of their own, whatever their names look like.
        if (folder is not null)
        {
            var content = _books.Read(folder.Path, context);
            if (content.AlternateVersions.Values.Any(v => v.Contains(file.Path, StringComparer.Ordinal)))
            {
                return IdentificationResult.NotAnItem(file);
            }

            alternateVersions = content.AlternateVersions.GetValueOrDefault(file.Path) ?? [];
            chapterNumber = content.ChapterNumbers.TryGetValue(file.Path, out var number) ? number : null;
        }

        var isOnDisc = folder is { Kind: null, Number: not null };
        var isFolderNamedAfterBook = folder is { Kind: null } && !isOnDisc;
        var name = isFolderNamedAfterBook ? folder!.Name : Path.GetFileNameWithoutExtension(file.Path);

        return new IdentificationResult
        {
            File = file,
            Candidates =
            [
                new IdentificationCandidate
                {
                    Kind = MediaKind.AudioBook,
                    Info = new ParsedMediaInfo
                    {
                        Name = name,
                        Year = _nameParser.Parse(name).Year,
                        IndexNumber = chapterNumber,
                        ParentIndexNumber = isOnDisc ? folder!.Number : null,
                        AlternateVersions = alternateVersions
                    },
                    Containers = folders.GetContainers()
                }
            ]
        };
    }
}
