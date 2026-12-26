using System;

namespace Jellyfin.Scanner.PostProcessing.Queue;

/// <summary>
/// How long to wait before a failed job is tried again.
/// </summary>
internal static class JobBackoff
{
    /// <summary>
    /// How many times a job is tried.
    /// </summary>
    public const int MaxAttempts = 5;

    private static readonly TimeSpan _first = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Gets how long a job stays abandoned. After that, a backfill can ask for it again.
    /// </summary>
    public static TimeSpan AbandonedFor { get; } = TimeSpan.FromDays(7);

    /// <summary>
    /// Gets the time to wait: 5 minutes after the first attempt, then four times as long after each further one.
    /// </summary>
    /// <param name="attempts">How many times the job was tried.</param>
    /// <returns>The time to wait.</returns>
    public static TimeSpan GetDelay(int attempts) => _first * Math.Pow(4, Math.Clamp(attempts, 1, MaxAttempts) - 1);
}
