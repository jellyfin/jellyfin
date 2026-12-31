namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// The stages of the scan pipeline.
/// </summary>
public enum ScanStage
{
    /// <summary>
    /// Stage 1: file scan.
    /// </summary>
    FileScan = 0,

    /// <summary>
    /// Stage 2: file identification.
    /// </summary>
    Identification = 1,

    /// <summary>
    /// Stage 2.5: container aggregation.
    /// </summary>
    Aggregation = 2,

    /// <summary>
    /// Stage 3: metadata enrichment.
    /// </summary>
    Enrichment = 3,

    /// <summary>
    /// Stage 4: persistence.
    /// </summary>
    Persistence = 4,

    /// <summary>
    /// Stage 5: post-processing (runs outside the scan).
    /// </summary>
    PostProcessing = 5
}
