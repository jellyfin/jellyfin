using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.FileScan;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identification.Folders;

/// <summary>
/// Identifies folders that represent a box set and hold no media, only a <c>collection.xml</c> with a list of items. A box
/// set folder with media in it is a container, see <see cref="BoxSetFolderRule"/>.
/// </summary>
internal sealed class BoxSetClassifier : IFileClassificationProvider
{
    private readonly FolderReader _folders;
    private readonly FolderChainReader _folderChain;

    /// <summary>
    /// Initializes a new instance of the <see cref="BoxSetClassifier"/> class.
    /// </summary>
    /// <param name="folders">The folder reader.</param>
    /// <param name="folderChain">The folder chain reader.</param>
    public BoxSetClassifier(FolderReader folders, FolderChainReader folderChain)
    {
        _folders = folders;
        _folderChain = folderChain;
    }

    /// <inheritdoc />
    public string Name => "Box set";

    /// <inheritdoc />
    public int Order => 4;

    /// <inheritdoc />
    public bool CanClassify(ScannedFile file, ScanContext context) => file.IsDirectory && !context.Root.HasPlaylistFolders;

    /// <inheritdoc />
    public ValueTask<IdentificationResult?> ClassifyAsync(ScannedFile file, ScanContext context, CancellationToken cancellationToken)
    {
        var folder = _folders.Read(file.Path, context);
        if (!BoxSetFolder.IsBoxSet(folder.Name, folder.Files) || _folders.GetDiscKind(folder, context) is not null)
        {
            return ValueTask.FromResult<IdentificationResult?>(null);
        }

        return ValueTask.FromResult<IdentificationResult?>(new IdentificationResult
        {
            File = file,
            IsConclusive = true,
            Candidates =
            [
                new IdentificationCandidate
                {
                    Kind = MediaKind.BoxSet,
                    Info = new ParsedMediaInfo { Name = BoxSetFolder.GetName(folder.Name), ProviderIds = PathProviderIds.Read(folder.Name) },
                    Containers = _folderChain.GetFolders(file, context).GetContainers()
                }
            ]
        });
    }
}
