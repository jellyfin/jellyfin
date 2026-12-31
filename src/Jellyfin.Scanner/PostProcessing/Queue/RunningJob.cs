using System.Threading.Tasks;

namespace Jellyfin.Scanner.PostProcessing.Queue;

/// <summary>
/// A job that is running.
/// </summary>
/// <param name="jobType">The job type.</param>
internal sealed class RunningJob(string jobType)
{
    /// <summary>
    /// Gets the job type.
    /// </summary>
    public string JobType { get; } = jobType;

    /// <summary>
    /// Gets or sets the task that runs the job.
    /// </summary>
    public Task Task { get; set; } = Task.CompletedTask;
}
