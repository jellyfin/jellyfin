using System;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// Event data for <see cref="ILibraryScanner.ProgressChanged"/>.
/// </summary>
public sealed class ScanProgressEventArgs : EventArgs
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ScanProgressEventArgs"/> class.
    /// </summary>
    /// <param name="progress">The progress snapshot.</param>
    public ScanProgressEventArgs(ScanProgress progress)
    {
        Progress = progress;
    }

    /// <summary>
    /// Gets the progress snapshot.
    /// </summary>
    public ScanProgress Progress { get; }
}
