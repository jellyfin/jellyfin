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
    /// Gets the candidates. There is more than one when the structure on disk is ambiguous, and none when the file was
    /// recognised but is not an item of its own, such as the second part of a stacked movie.
    /// </summary>
    public required IReadOnlyList<IdentificationCandidate> Candidates { get; init; }

    /// <summary>
    /// Gets a value indicating whether the result is final, so that no further classifier is asked about the file.
    /// </summary>
    public bool IsConclusive { get; init; }

    /// <summary>
    /// Gets a value indicating whether the file is nothing that belongs in the library, such as a sample next to its movie. If it
    /// was an item so far, that one is deleted.
    /// </summary>
    public bool IsExcluded { get; init; }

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

    /// <summary>
    /// Creates the result for a file that belongs to another item, or to none, and must not become an item itself.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <returns>A conclusive result without candidates.</returns>
    public static IdentificationResult NotAnItem(ScannedFile file)
        => new() { File = file, Candidates = [], IsConclusive = true };

    /// <summary>
    /// Creates the result for a file that does not belong in the library at all.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <returns>A conclusive result without candidates.</returns>
    public static IdentificationResult Excluded(ScannedFile file)
        => NotAnItem(file) with { IsExcluded = true };
}
