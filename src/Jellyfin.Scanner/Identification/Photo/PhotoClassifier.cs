using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Identification.Folders;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identification.Photo;

/// <summary>
/// Identifies photos.
/// </summary>
internal sealed class PhotoClassifier : IFileClassificationProvider
{
    private readonly PhotoRules _photos;
    private readonly FolderChainReader _folderChain;

    /// <summary>
    /// Initializes a new instance of the <see cref="PhotoClassifier"/> class.
    /// </summary>
    /// <param name="photos">The photo rules.</param>
    /// <param name="folderChain">The folder chain reader.</param>
    public PhotoClassifier(PhotoRules photos, FolderChainReader folderChain)
    {
        _photos = photos;
        _folderChain = folderChain;
    }

    /// <inheritdoc />
    public string Name => "Photo";

    /// <inheritdoc />
    public int Order => 60;

    /// <inheritdoc />
    public bool CanClassify(ScannedFile file, ScanContext context)
        => PhotoRules.AreEnabled(context) && !file.IsDirectory && _photos.IsImage(file.Path);

    /// <inheritdoc />
    public ValueTask<IdentificationResult?> ClassifyAsync(ScannedFile file, ScanContext context, CancellationToken cancellationToken)
        => ValueTask.FromResult<IdentificationResult?>(_photos.IsPhoto(file.Path)
            ? new IdentificationResult
            {
                File = file,
                Candidates =
                [
                    new IdentificationCandidate
                    {
                        Kind = MediaKind.Photo,
                        Info = new ParsedMediaInfo { Name = Path.GetFileNameWithoutExtension(file.Path) },
                        Containers = _folderChain.GetFolders(file, context).GetContainers()
                    }
                ]
            }
            : IdentificationResult.NotAnItem(file));
}
