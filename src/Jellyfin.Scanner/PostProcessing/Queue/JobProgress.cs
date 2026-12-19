using System;
using System.Threading;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.PostProcessing.Queue;

/// <summary>
/// Keeps the progress of the queue.
/// </summary>
internal sealed class JobProgress
{
    private readonly Lock _lock = new();
    private int _finished;
    private int _failed;

    /// <summary>
    /// Raised when the progress has changed.
    /// </summary>
    public event EventHandler<PostProcessingProgressEventArgs>? Changed;

    /// <summary>
    /// Gets the latest progress.
    /// </summary>
    public PostProcessingProgress Current { get; private set; } = new();

    /// <summary>
    /// Counts a finished job.
    /// </summary>
    /// <param name="failed">Whether it failed.</param>
    public void AddFinished(bool failed)
    {
        lock (_lock)
        {
            _finished++;
            _failed += failed ? 1 : 0;
        }
    }

    /// <summary>
    /// Publishes the progress. When nothing is left to do, the next job starts a new count.
    /// </summary>
    /// <param name="ready">The number of jobs that can run.</param>
    /// <param name="running">The number of jobs that are running.</param>
    /// <returns>The progress.</returns>
    public PostProcessingProgress Publish(int ready, int running)
    {
        PostProcessingProgress progress;
        lock (_lock)
        {
            progress = new PostProcessingProgress { Ready = ready, Running = running, Finished = _finished, Failed = _failed };
            if (ready + running == 0)
            {
                _finished = 0;
                _failed = 0;
                if (progress.Finished == 0)
                {
                    // Nothing happened since the last time.
                    return Current;
                }
            }

            if (progress == Current)
            {
                return progress;
            }

            Current = progress;
        }

        Changed?.Invoke(this, new PostProcessingProgressEventArgs(progress));
        return progress;
    }
}
