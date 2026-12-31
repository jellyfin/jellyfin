using System;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;

namespace Jellyfin.Scanner.Configuration;

/// <summary>
/// Helpers for reading <see cref="ScannerOptions"/>.
/// </summary>
public static class ScannerConfigurationExtensions
{
    /// <summary>
    /// The key of the named configuration.
    /// </summary>
    public const string ConfigurationKey = "scanner";

    /// <summary>
    /// Gets the scanner options.
    /// </summary>
    /// <param name="configurationManager">The configuration manager.</param>
    /// <returns>The scanner options.</returns>
    public static ScannerOptions GetScannerOptions(this IConfigurationManager configurationManager)
        => configurationManager.GetConfiguration<ScannerOptions>(ConfigurationKey);

    /// <summary>
    /// Gets the effective degree of parallelism for a stage. Values below 1 fall back to the stage default.
    /// </summary>
    /// <param name="options">The scanner options.</param>
    /// <param name="stage">The stage.</param>
    /// <returns>The degree of parallelism, at least 1.</returns>
    public static int GetMaxDegreeOfParallelism(this ScannerOptions options, ScanStage stage)
    {
        ArgumentNullException.ThrowIfNull(options);

        var (configured, fallback) = stage switch
        {
            ScanStage.FileScan => (options.FileScanMaxDegreeOfParallelism, 1),
            ScanStage.Identification or ScanStage.Aggregation => (options.IdentificationMaxDegreeOfParallelism, Environment.ProcessorCount),
            ScanStage.Enrichment => (options.EnrichmentMaxDegreeOfParallelism, 4),
            ScanStage.Persistence => (options.PersistenceMaxDegreeOfParallelism, 1),
            ScanStage.PostProcessing => (options.PostProcessingMaxDegreeOfParallelism, 1),
            _ => throw new ArgumentOutOfRangeException(nameof(stage), stage, "Unknown scan stage.")
        };

        return configured > 0 ? configured : Math.Max(1, fallback);
    }

    /// <summary>
    /// Gets how many post-processing jobs of one type may run at once.
    /// </summary>
    /// <param name="options">The scanner options.</param>
    /// <param name="jobType">The job type.</param>
    /// <returns>The degree of parallelism, at least 1.</returns>
    public static int GetJobLimit(this ScannerOptions options, string jobType)
    {
        ArgumentNullException.ThrowIfNull(options);

        var limit = Array.Find(options.PostProcessingJobLimits ?? [], l => string.Equals(l.JobType, jobType, StringComparison.OrdinalIgnoreCase));
        return Math.Max(1, limit?.MaxDegreeOfParallelism ?? 1);
    }
}
