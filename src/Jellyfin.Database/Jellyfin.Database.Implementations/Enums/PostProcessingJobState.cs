namespace Jellyfin.Database.Implementations.Enums;

/// <summary>
/// The state of a job in the post-processing queue.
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
    /// Finished successfully or skipped because the work was already done. Such jobs are not kept in the database.
    /// </summary>
    Completed = 2,

    /// <summary>
    /// Failed and will be retried after a backoff.
    /// </summary>
    Failed = 3,

    /// <summary>
    /// Failed too often, or in a way that retrying does not help with. It stays until the file changes or a backfill
    /// asks for it again after some days.
    /// </summary>
    Abandoned = 4
}
