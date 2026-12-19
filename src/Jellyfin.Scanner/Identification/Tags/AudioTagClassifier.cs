using System.Threading;
using System.Threading.Tasks;
using Emby.Naming.Common;
using Jellyfin.Scanner.Identification.Music;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identification.Tags;

/// <summary>
/// Adds what the tags of an audio file say about its identity.
/// </summary>
internal sealed class AudioTagClassifier : IFileClassificationProvider
{
    private readonly NamingOptions _namingOptions;
    private readonly AudioTagReader _tags;

    /// <summary>
    /// Initializes a new instance of the <see cref="AudioTagClassifier"/> class.
    /// </summary>
    /// <param name="namingOptions">The naming options.</param>
    /// <param name="tags">The tag reader.</param>
    public AudioTagClassifier(NamingOptions namingOptions, AudioTagReader tags)
    {
        _namingOptions = namingOptions;
        _tags = tags;
    }

    /// <inheritdoc />
    public string Name => "Audio tags";

    /// <inheritdoc />
    public int Order => 90;

    /// <inheritdoc />
    /// <remarks>
    /// The tags are part of the file, so there is nothing new in a file that did not change. Opening every song in every
    /// scan would be slow.
    /// </remarks>
    public bool CanClassify(ScannedFile file, ScanContext context)
        => file.ChangeKind != FileChangeKind.Unchanged && AudioClassifier.GetKind(file, context, _namingOptions) is not null;

    /// <inheritdoc />
    public ValueTask<IdentificationResult?> ClassifyAsync(ScannedFile file, ScanContext context, CancellationToken cancellationToken)
        => ValueTask.FromResult(_tags.Read(file.Path, context.LibraryOptions) is { } info
            ? new IdentificationResult
            {
                File = file,
                Candidates = [new IdentificationCandidate { Kind = AudioClassifier.GetKind(file, context, _namingOptions)!.Value, Info = info }]
            }
            : null);
}
