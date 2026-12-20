namespace Jellyfin.Api.Models.ScannerDtos;

/// <summary>
/// Whether something is being scanned or refreshed.
/// </summary>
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
    /// Running.
    /// </summary>
    Running = 2
}
