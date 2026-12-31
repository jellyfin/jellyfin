using System;

namespace Jellyfin.Scanner.PostProcessing.Queue;

/// <summary>
/// Whether jobs of a type may run now.
/// </summary>
/// <param name="IsAutomatic">Whether the jobs run without somebody asking for them.</param>
/// <param name="IsOpen">Whether the jobs may run now.</param>
/// <param name="ClosesAt">When the jobs have to stop, or <c>null</c> if they do not.</param>
internal readonly record struct JobTiming(bool IsAutomatic, bool IsOpen, DateTimeOffset? ClosesAt)
{
    /// <summary>
    /// Gets the timing of jobs that run at any time.
    /// </summary>
    public static JobTiming Anytime { get; } = new(true, true, null);

    /// <summary>
    /// Gets the timing of jobs that only run when somebody asks for them.
    /// </summary>
    public static JobTiming OnRequest { get; } = new(false, false, null);

    /// <summary>
    /// Gets the timing of jobs that have to wait.
    /// </summary>
    public static JobTiming Closed { get; } = new(true, false, null);
}
