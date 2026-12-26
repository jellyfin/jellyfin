#pragma warning disable CA1819 // Properties should not return arrays

namespace MediaBrowser.Model.Configuration;

/// <summary>
/// The library scanner options DTO for API use.
/// </summary>
public class ScannerOptionsDto
{
    /// <summary>
    /// Gets or sets how many library roots Stage 1 (file scan) walks at once.
    /// </summary>
    public int FileScanMaxDegreeOfParallelism { get; set; }

    /// <summary>
    /// Gets or sets how many files Stage 2 (identification) classifies at once. Zero or less means the number of processors.
    /// </summary>
    public int IdentificationMaxDegreeOfParallelism { get; set; }

    /// <summary>
    /// Gets or sets how many items Stage 3 (metadata enrichment) enriches at once.
    /// </summary>
    public int EnrichmentMaxDegreeOfParallelism { get; set; }

    /// <summary>
    /// Gets or sets limits for single metadata and image providers, for example because a website only allows so many requests.
    /// A provider that is not listed is only limited by <see cref="EnrichmentMaxDegreeOfParallelism"/>.
    /// </summary>
    // MetadataProviderLimit is an internal model that is used directly instead of a DTO, so changing it changes the API.
    public MetadataProviderLimit[] MetadataProviderLimits { get; set; } = null!;

    /// <summary>
    /// Gets or sets how many writers Stage 4 (persistence) uses. For now there is always exactly one, whatever this is set to.
    /// </summary>
    public int PersistenceMaxDegreeOfParallelism { get; set; }

    /// <summary>
    /// Gets or sets how many Stage 5 (post-processing) jobs of all types together run at once.
    /// </summary>
    public int PostProcessingMaxDegreeOfParallelism { get; set; }

    /// <summary>
    /// Gets or sets how many jobs of single types run at once. A type that is not listed runs one at a time.
    /// <see cref="PostProcessingMaxDegreeOfParallelism"/> limits all of them together, so it has to be raised as well.
    /// </summary>
    // PostProcessingJobLimit is an internal model that is used directly instead of a DTO, so changing it changes the API.
    public PostProcessingJobLimit[] PostProcessingJobLimits { get; set; } = null!;

    /// <summary>
    /// Gets or sets a value indicating whether the library monitor keeps watching the file system while a scan runs.
    /// </summary>
    public bool KeepLibraryMonitorRunning { get; set; }
}
