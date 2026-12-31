namespace MediaBrowser.Model.Configuration;

/// <summary>
/// How much the library scanner may ask of one online provider.
/// </summary>
public class MetadataProviderLimit
{
    /// <summary>
    /// Gets or sets the name of the provider, such as <c>TheMovieDb</c>.
    /// </summary>
    public string ProviderName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets how many metadata lookups, searches and image downloads run at once. Zero means no limit.
    /// </summary>
    public int MaxDegreeOfParallelism { get; set; }

    /// <summary>
    /// Gets or sets how many milliseconds have to pass from the start of one of them to the next.
    /// </summary>
    public int MinimumIntervalMilliseconds { get; set; }
}
