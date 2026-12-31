namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// A snapshot of the progress of post-processing. It is independent of the progress of scans.
/// </summary>
public sealed record PostProcessingProgress
{
    /// <summary>
    /// Gets the number of jobs that can run now and have not started. Jobs that wait for their time of the day or
    /// for another attempt are not included.
    /// </summary>
    public int Ready { get; init; }

    /// <summary>
    /// Gets the number of jobs that are running.
    /// </summary>
    public int Running { get; init; }

    /// <summary>
    /// Gets the number of jobs that finished since the queue last had nothing to do.
    /// </summary>
    public int Finished { get; init; }

    /// <summary>
    /// Gets the number of jobs that failed since the queue last had nothing to do. They are included in <see cref="Finished"/>.
    /// </summary>
    public int Failed { get; init; }

    /// <summary>
    /// Gets the overall progress, from 0 to 100.
    /// </summary>
    public double Percent => Ready + Running == 0 ? 100 : 100d * Finished / (Finished + Running + Ready);
}
