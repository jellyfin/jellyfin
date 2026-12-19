using System;
using System.Collections.Generic;

namespace Jellyfin.Scanner.PostProcessing.Queue;

/// <summary>
/// Which jobs can start.
/// </summary>
internal sealed record JobFilter
{
    /// <summary>
    /// Gets the types whose jobs may run now.
    /// </summary>
    public IReadOnlyList<string> OpenTypes { get; init; } = [];

    /// <summary>
    /// Gets the types of which only the jobs that ignore the schedule may run now.
    /// </summary>
    public IReadOnlyList<string> ClosedTypes { get; init; } = [];

    /// <summary>
    /// Gets the IDs of the jobs that are running.
    /// </summary>
    public IReadOnlyList<Guid> RunningIds { get; init; } = [];

    /// <summary>
    /// Gets the time.
    /// </summary>
    public required DateTime Now { get; init; }

    /// <summary>
    /// Gets a value indicating whether no job can start.
    /// </summary>
    public bool IsEmpty => OpenTypes.Count == 0 && ClosedTypes.Count == 0;
}
