using System;
using System.Collections.Generic;
using System.Linq;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// The output of Stage 2 for one <see cref="ScannedFile"/>.
/// </summary>
public sealed record IdentificationResult
{
    /// <summary>
    /// Gets the file that was identified.
    /// </summary>
    public required ScannedFile File { get; init; }

    /// <summary>
    /// Gets the candidates. There is more than one when the structure on disk is ambiguous.
    /// </summary>
    public required IReadOnlyList<IdentificationCandidate> Candidates { get; init; }

    /// <summary>
    /// Gets a value indicating whether more than one candidate remains.
    /// </summary>
    public bool IsAmbiguous => Candidates.Count > 1;

    /// <summary>
    /// Gets the candidate with the highest confidence. The first one wins a tie.
    /// </summary>
    public IdentificationCandidate Best => Candidates.Count == 0
        ? throw new InvalidOperationException("The identification result has no candidates.")
        : Candidates.MaxBy(c => c.Confidence)!;
}
