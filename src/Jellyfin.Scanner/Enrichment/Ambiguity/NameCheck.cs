using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Identification.Tv;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Enrichment.Ambiguity;

/// <summary>
/// Looks at how the name of an episode is written: hardly any movie has <c>S01E01</c> in its name.
/// </summary>
internal sealed class NameCheck : IAmbiguityCheck
{
    private const double Evidence = 0.25;

    private readonly EpisodeNameParser _episodeNames;

    /// <summary>
    /// Initializes a new instance of the <see cref="NameCheck"/> class.
    /// </summary>
    /// <param name="episodeNames">The parser for episode names.</param>
    public NameCheck(EpisodeNameParser episodeNames)
    {
        _episodeNames = episodeNames;
    }

    /// <inheritdoc />
    public ValueTask<double> GetEvidenceAsync(
        ScannedFile file,
        IdentificationCandidate candidate,
        ScanContext context,
        EnrichmentOptions options,
        CancellationToken cancellationToken)
        => ValueTask.FromResult(candidate.Kind == MediaKind.Episode && _episodeNames.IsUnmistakable(file.Path, file.IsDirectory) ? Evidence : 0);
}
