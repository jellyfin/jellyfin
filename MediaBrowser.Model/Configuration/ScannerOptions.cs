using System;

namespace MediaBrowser.Model.Configuration;

/// <summary>
/// Settings for the library scanner, stored as the <c>scanner</c> named configuration.
/// </summary>
public class ScannerOptions
{
    /// <summary>
    /// Gets or sets a value indicating whether library scans use the new staged scanner instead of the legacy one.
    /// </summary>
    public bool UseNewScanner { get; set; }

    /// <summary>
    /// Gets or sets how many library roots Stage 1 (file scan) walks at once.
    /// </summary>
    public int FileScanMaxDegreeOfParallelism { get; set; } = 1;

    /// <summary>
    /// Gets or sets how many files Stage 2 (identification) classifies at once. Zero or less means the number of processors.
    /// </summary>
    public int IdentificationMaxDegreeOfParallelism { get; set; }

    /// <summary>
    /// Gets or sets how many items Stage 3 (metadata enrichment) enriches at once.
    /// </summary>
    public int EnrichmentMaxDegreeOfParallelism { get; set; } = 4;

    /// <summary>
    /// Gets or sets limits for single metadata and image providers, for example because a website only allows so many requests.
    /// A provider that is not listed is only limited by <see cref="EnrichmentMaxDegreeOfParallelism"/>.
    /// </summary>
    public MetadataProviderLimit[] MetadataProviderLimits { get; set; } = Array.Empty<MetadataProviderLimit>();

    /// <summary>
    /// Gets or sets how many writers Stage 4 (persistence) uses. For now there is always exactly one, whatever this is set to.
    /// </summary>
    public int PersistenceMaxDegreeOfParallelism { get; set; } = 1;

    /// <summary>
    /// Gets or sets how many Stage 5 (post-processing) jobs of all types together run at once.
    /// </summary>
    public int PostProcessingMaxDegreeOfParallelism { get; set; } = 1;

    /// <summary>
    /// Gets or sets how many jobs of single types run at once. A type that is not listed runs one at a time.
    /// <see cref="PostProcessingMaxDegreeOfParallelism"/> limits all of them together, so it has to be raised as well.
    /// </summary>
    public PostProcessingJobLimit[] PostProcessingJobLimits { get; set; } = Array.Empty<PostProcessingJobLimit>();

    /// <summary>
    /// Gets or sets a value indicating whether the library monitor keeps watching the file system while a scan runs.
    /// Only used by the new scanner; the legacy scanner always stops the monitor.
    /// </summary>
    public bool KeepLibraryMonitorRunning { get; set; } = true;
}
