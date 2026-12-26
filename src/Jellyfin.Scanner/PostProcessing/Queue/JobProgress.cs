using System;
using System.Threading;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.PostProcessing.Queue;

/// <summary>
/// Keeps the progress of the queue.
/// </summary>
internal sealed class JobProgress
{
    private State _state = new(0, 0, new PostProcessingProgress());

    /// <summary>
    /// Raised when the progress has changed.
    /// </summary>
    public event EventHandler<PostProcessingProgressEventArgs>? Changed;

    /// <summary>
    /// Gets the latest progress.
    /// </summary>
    public PostProcessingProgress Current => Volatile.Read(ref _state).Current;

    /// <summary>
    /// Counts a finished job.
    /// </summary>
    /// <param name="failed">Whether it failed.</param>
    public void AddFinished(bool failed)
        => Update(s => s with { Finished = s.Finished + 1, Failed = s.Failed + (failed ? 1 : 0) });

    /// <summary>
    /// Publishes the progress. When nothing is left to do, the next job starts a new count.
    /// </summary>
    /// <param name="ready">The number of jobs that can run.</param>
    /// <param name="running">The number of jobs that are running.</param>
    /// <returns>The progress.</returns>
    public PostProcessingProgress Publish(int ready, int running)
    {
        var (old, updated) = Update(s =>
        {
            var progress = new PostProcessingProgress { Ready = ready, Running = running, Finished = s.Finished, Failed = s.Failed };
            return ready + running > 0
                ? s with { Current = progress }

                // Without a finished job nothing happened since the last time.
                : new State(0, 0, s.Finished == 0 ? s.Current : progress);
        });
        if (updated.Current != old.Current)
        {
            Changed?.Invoke(this, new PostProcessingProgressEventArgs(updated.Current));
        }

        return updated.Current;
    }

    private (State Old, State Updated) Update(Func<State, State> change)
    {
        while (true)
        {
            var old = Volatile.Read(ref _state);
            var updated = change(old);
            if (ReferenceEquals(Interlocked.CompareExchange(ref _state, updated, old), old))
            {
                return (old, updated);
            }
        }
    }

    private sealed record State(int Finished, int Failed, PostProcessingProgress Current);
}
