using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Enrichment.Ambiguity;

/// <summary>
/// Looks for evidence that a file is what one of its candidates says.
/// </summary>
internal interface IAmbiguityCheck
{
    /// <summary>
    /// Checks a candidate.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <param name="candidate">The candidate.</param>
    /// <param name="context">The scan context.</param>
    /// <param name="options">The enrichment options.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>What to add to the confidence of the candidate. 0 if there is no evidence for it.</returns>
    ValueTask<double> GetEvidenceAsync(
        ScannedFile file,
        IdentificationCandidate candidate,
        ScanContext context,
        EnrichmentOptions options,
        CancellationToken cancellationToken);
}
