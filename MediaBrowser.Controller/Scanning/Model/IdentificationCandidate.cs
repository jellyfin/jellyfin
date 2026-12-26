using System.Collections.Generic;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// One possible identity of a <see cref="ScannedFile"/>.
/// </summary>
public sealed record IdentificationCandidate
{
    /// <summary>
    /// Gets what the file is.
    /// </summary>
    public required MediaKind Kind { get; init; }

    /// <summary>
    /// Gets the confidence in this candidate, from 0 (a guess) to 1 (certain).
    /// </summary>
    public double Confidence { get; init; } = 1d;

    /// <summary>
    /// Gets the parsed fields.
    /// </summary>
    public ParsedMediaInfo Info { get; init; } = ParsedMediaInfo.Empty;

    /// <summary>
    /// Gets the containers this item belongs to, outermost first (for example <c>Series</c>, then <c>Season</c>).
    /// </summary>
    public IReadOnlyList<ContainerKey> Containers { get; init; } = [];

    /// <summary>
    /// Gets the name of the <see cref="IFileClassificationProvider"/> that produced this candidate.
    /// </summary>
    public string? ProviderName { get; init; }
}
