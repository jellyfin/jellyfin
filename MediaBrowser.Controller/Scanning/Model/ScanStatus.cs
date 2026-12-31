namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// How a scan ended.
/// </summary>
public enum ScanStatus
{
    /// <summary>
    /// The scan finished.
    /// </summary>
    Completed = 0,

    /// <summary>
    /// The scan was cancelled. Committed subtrees stay committed.
    /// </summary>
    Cancelled = 1,

    /// <summary>
    /// The scan stopped because of an error.
    /// </summary>
    Failed = 2,

    /// <summary>
    /// The request was merged into another request and did not run on its own.
    /// </summary>
    Coalesced = 3
}
