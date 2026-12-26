using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Aggregation;
using Jellyfin.Scanner.Aggregation.Stored;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Enrichment.Ambiguity;

/// <summary>
/// Decides what a file is when the classifiers of Stage 2 found more than one answer.
/// </summary>
/// <remarks>
/// It runs before Stage 2.5. A file that is taken for an episode at first would otherwise already have added a series to the
/// library by the time it turns out to be a movie.
/// </remarks>
internal sealed class AmbiguityResolver
{
    /// <summary>
    /// How far ahead a candidate must be. An NFO file (0.95) settles it against a file name that merely looks like that of an
    /// episode (0.7), but the name alone does not settle it against a movie (0.5).
    /// </summary>
    private const double RequiredLead = 0.22;

    private readonly LibraryStructures _structures;
    private readonly CarrierFactory _carriers;
    private readonly IReadOnlyList<IAmbiguityCheck> _checks;
    private readonly ILogger<AmbiguityResolver> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="AmbiguityResolver"/> class.
    /// </summary>
    /// <param name="structures">The structure of the libraries.</param>
    /// <param name="carriers">The carrier factory.</param>
    /// <param name="checks">The checks, the cheapest first.</param>
    /// <param name="logger">The logger.</param>
    public AmbiguityResolver(LibraryStructures structures, CarrierFactory carriers, IEnumerable<IAmbiguityCheck> checks, ILogger<AmbiguityResolver> logger)
    {
        _structures = structures;
        _carriers = carriers;
        _checks = checks.ToList();
        _logger = logger;
    }

    /// <summary>
    /// Picks one of the candidates.
    /// </summary>
    /// <param name="result">What Stage 2 found.</param>
    /// <param name="context">The scan context.</param>
    /// <param name="options">The enrichment options.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>
    /// The result with only the right candidate. If it is still not clear which one that is, all of them with their new
    /// confidence, and the item counts as unidentified. The first one is then the best guess.
    /// </returns>
    public async ValueTask<IdentificationResult> ResolveAsync(
        IdentificationResult result,
        ScanContext context,
        EnrichmentOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(options);

        var candidates = Sort(result.Candidates);
        var (stored, isGuess) = IsDecided(candidates) ? default : FindStored(result, context);
        if (stored is not null && !isGuess)
        {
            candidates = [stored];
        }

        foreach (var check in _checks)
        {
            if (IsDecided(candidates))
            {
                break;
            }

            var checkedCandidates = new List<IdentificationCandidate>(candidates.Count);
            foreach (var candidate in candidates)
            {
                var evidence = await check.GetEvidenceAsync(result.File, candidate, context, options, cancellationToken).ConfigureAwait(false);
                checkedCandidates.Add(candidate with { Confidence = candidate.Confidence + evidence });
            }

            candidates = Sort(checkedCandidates);
        }

        if (IsDecided(candidates))
        {
            return result with { Candidates = candidates.Take(1).ToList() };
        }

        _logger.LogInformation(
            "{Path} could be any of {Kinds}, adding it as unidentified",
            result.File.Path,
            string.Join(", ", candidates.Select(c => c.Kind)));

        // Without anything new, it stays what it was stored as.
        if (candidates.Find(c => c.Kind == stored?.Kind) is { } previous)
        {
            var best = previous with { Confidence = candidates[0].Confidence };
            candidates = [best, .. candidates.Where(c => c != previous)];
        }

        return result with { Candidates = candidates };
    }

    private static bool IsDecided(List<IdentificationCandidate> candidates)
        => candidates.Count < 2 || candidates[0].Confidence - candidates[1].Confidence >= RequiredLead;

    private static List<IdentificationCandidate> Sort(IEnumerable<IdentificationCandidate> candidates)
        => candidates.OrderByDescending(c => c.Confidence).ToList();

    // The decision was made when the file was added, or by the user since then. An item that was never refreshed can also be the
    // best guess of an earlier scan.
    private (IdentificationCandidate? Candidate, bool IsGuess) FindStored(IdentificationResult result, ScanContext context)
        => result.File.KnownItemId is { } id && _structures.Get(context).Find(id) is { } item
            ? (result.Candidates.FirstOrDefault(c => _carriers.Create(result.File, c, context)?.GetType().FullName == item.Type), item is { DateLastRefreshedUtc: null, IsLocked: false })
            : default;
}
