using System;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// Event data for <see cref="ILibraryScanner.ScanCompleted"/>.
/// </summary>
public sealed class ScanCompletedEventArgs : EventArgs
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ScanCompletedEventArgs"/> class.
    /// </summary>
    /// <param name="result">The scan result.</param>
    public ScanCompletedEventArgs(ScanResult result)
    {
        Result = result;
    }

    /// <summary>
    /// Gets the scan result.
    /// </summary>
    public ScanResult Result { get; }
}
