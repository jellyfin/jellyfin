using System;

namespace MediaBrowser.Controller.Scanning.Model;

/// <summary>
/// Event data for <see cref="IPostProcessingQueue.ProgressChanged"/>.
/// </summary>
public sealed class PostProcessingProgressEventArgs : EventArgs
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PostProcessingProgressEventArgs"/> class.
    /// </summary>
    /// <param name="progress">The progress snapshot.</param>
    public PostProcessingProgressEventArgs(PostProcessingProgress progress)
    {
        Progress = progress;
    }

    /// <summary>
    /// Gets the progress snapshot.
    /// </summary>
    public PostProcessingProgress Progress { get; }
}
