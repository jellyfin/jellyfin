namespace MediaBrowser.Model.Configuration;

/// <summary>
/// How many jobs of one type the post-processing queue runs at once.
/// </summary>
public class PostProcessingJobLimit
{
    /// <summary>
    /// Gets or sets the job type, for example <c>Trickplay</c>.
    /// </summary>
    public string JobType { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets how many jobs of the type run at once.
    /// </summary>
    public int MaxDegreeOfParallelism { get; set; } = 1;
}
