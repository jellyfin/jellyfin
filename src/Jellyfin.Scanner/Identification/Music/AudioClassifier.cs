using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Emby.Naming.Audio;
using Emby.Naming.Common;
using Emby.Naming.Video;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Identification.Folders;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identification.Music;

/// <summary>
/// Identifies songs.
/// </summary>
internal sealed class AudioClassifier : IFileClassificationProvider
{
    private readonly NamingOptions _namingOptions;
    private readonly FolderChainReader _folderChain;

    /// <summary>
    /// Initializes a new instance of the <see cref="AudioClassifier"/> class.
    /// </summary>
    /// <param name="namingOptions">The naming options.</param>
    /// <param name="folderChain">The folder chain reader.</param>
    public AudioClassifier(NamingOptions namingOptions, FolderChainReader folderChain)
    {
        _namingOptions = namingOptions;
        _folderChain = folderChain;
    }

    /// <inheritdoc />
    public string Name => "Audio";

    /// <inheritdoc />
    public int Order => 30;

    /// <summary>
    /// Checks whether a file is audio. A cue sheet is not, although it has one of the extensions: it describes the audio file next to it.
    /// </summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="namingOptions">The naming options.</param>
    /// <returns><c>true</c> if it is.</returns>
    public static bool IsAudio(string path, NamingOptions namingOptions)
        => AudioFileParser.IsAudioFile(path, namingOptions) && !Path.GetExtension(path.AsSpan()).Equals(".cue", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Gets what the audio files of a library are.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <param name="context">The scan context.</param>
    /// <param name="namingOptions">The naming options.</param>
    /// <returns>The kind, or <c>null</c> if the file is not audio or the library has none.</returns>
    public static MediaKind? GetKind(ScannedFile file, ScanContext context, NamingOptions namingOptions)
    {
        if (file.IsDirectory || !IsAudio(file.Path, namingOptions))
        {
            return null;
        }

        return context.CollectionType switch
        {
            CollectionType.music => MediaKind.Audio,
            CollectionType.books => MediaKind.AudioBook,

            // Some extensions are used for both, and then the file is more likely a video.
            null when !VideoResolver.IsVideoFile(file.Path, namingOptions) => MediaKind.Audio,
            _ => null
        };
    }

    /// <inheritdoc />
    public bool CanClassify(ScannedFile file, ScanContext context) => GetKind(file, context, _namingOptions) == MediaKind.Audio;

    /// <inheritdoc />
    public ValueTask<IdentificationResult?> ClassifyAsync(ScannedFile file, ScanContext context, CancellationToken cancellationToken)
        => ValueTask.FromResult<IdentificationResult?>(new IdentificationResult
        {
            File = file,
            Candidates =
            [
                new IdentificationCandidate
                {
                    Kind = MediaKind.Audio,
                    Info = new ParsedMediaInfo { Name = Path.GetFileNameWithoutExtension(file.Path) },
                    Containers = _folderChain.GetFolders(file, context).GetContainers()
                }
            ]
        });
}
