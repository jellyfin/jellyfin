namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// The state of a <see cref="PostProcessingJob"/> in the queue.
/// </summary>
public enum PostProcessingJobState
{
    /// <summary>
    /// Waiting to run.
    /// </summary>
    Pending = 0,

    /// <summary>
    /// Currently running.
    /// </summary>
    Running = 1,

    /// <summary>
    /// Finished successfully or skipped because the work was already done.
    /// </summary>
    Completed = 2,

    /// <summary>
    /// Failed and will be retried after a backoff.
    /// </summary>
    Failed = 3,

    /// <summary>
    /// Failed too often and will not be retried.
    /// </summary>
    Abandoned = 4
}
