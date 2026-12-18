namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// What an <see cref="IPostProcessingJobHandler"/> reports after handling a job.
/// </summary>
public enum PostProcessingJobOutcome
{
    /// <summary>
    /// The work was done.
    /// </summary>
    Completed = 0,

    /// <summary>
    /// The work was already done or does not apply to the item.
    /// </summary>
    Skipped = 1,

    /// <summary>
    /// The work failed and should be retried later.
    /// </summary>
    Retry = 2,

    /// <summary>
    /// The work failed and retrying will not help.
    /// </summary>
    Failed = 3
}
