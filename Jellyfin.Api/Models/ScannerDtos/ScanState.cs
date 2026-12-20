namespace Jellyfin.Api.Models.ScannerDtos;

/// <summary>
/// Whether something is being scanned or refreshed.
/// </summary>
/// <remarks>
/// The state of several scans together is the highest one, so a scan that goes on counts more than one that is stopping.
/// </remarks>
public enum ScanState
{
    /// <summary>
    /// Nothing is running or waiting.
    /// </summary>
    Idle = 0,

    /// <summary>
    /// Waiting for other scans.
    /// </summary>
    Waiting = 1,

    /// <summary>
    /// Still running, but requested to stop.
    /// </summary>
    Stopping = 2,

    /// <summary>
    /// Running.
    /// </summary>
    Running = 3
}
