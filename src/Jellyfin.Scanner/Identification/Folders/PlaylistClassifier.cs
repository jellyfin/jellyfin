using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.FileScan;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identification.Folders;

/// <summary>
/// Identifies playlist files, and folders that represent a playlist.
/// </summary>
internal sealed class PlaylistClassifier : IFileClassificationProvider
{
    private readonly FolderReader _folders;
    private readonly FolderChainReader _folderChain;

    /// <summary>
    /// Initializes a new instance of the <see cref="PlaylistClassifier"/> class.
    /// </summary>
    /// <param name="folders">The folder reader.</param>
    /// <param name="folderChain">The folder chain reader.</param>
    public PlaylistClassifier(FolderReader folders, FolderChainReader folderChain)
    {
        _folders = folders;
        _folderChain = folderChain;
    }

    /// <inheritdoc />
    public string Name => "Playlist";

    /// <inheritdoc />
    public int Order => 5;

    /// <inheritdoc />
    public bool CanClassify(ScannedFile file, ScanContext context)
        => file.IsDirectory
            || (context.CollectionType is null or CollectionType.music
                && Playlist.SupportedExtensions.Contains(Path.GetExtension(file.Path), StringComparer.OrdinalIgnoreCase));

    /// <inheritdoc />
    public ValueTask<IdentificationResult?> ClassifyAsync(ScannedFile file, ScanContext context, CancellationToken cancellationToken)
    {
        string name;
        if (file.IsDirectory)
        {
            // All other folders found by the scan are discs, or box sets, which the box set classifier takes first.
            var folder = _folders.Read(file.Path, context);
            if (!context.Root.HasPlaylistFolders && (!PlaylistFolder.IsPlaylist(folder.Name, folder.Files) || _folders.GetDiscKind(folder, context) is not null))
            {
                return ValueTask.FromResult<IdentificationResult?>(null);
            }

            name = folder.Name.Replace(PlaylistFolder.NameMarker, string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
        }
        else
        {
            name = Path.GetFileNameWithoutExtension(file.Path);
        }

        return ValueTask.FromResult<IdentificationResult?>(new IdentificationResult
        {
            File = file,
            IsConclusive = true,
            Candidates =
            [
                new IdentificationCandidate
                {
                    Kind = MediaKind.Playlist,
                    Info = new ParsedMediaInfo { Name = name },
                    Containers = _folderChain.GetFolders(file, context).GetContainers()
                }
            ]
        });
    }
}
