using System;
using System.Threading;
using System.Threading.Tasks;

namespace MediaBrowser.Controller.Library
{
    /// <summary>
    /// An interface for tasks that run after the media library scan.
    /// </summary>
    /// <remarks>
    /// The whole scan waits for such a task, and the task does not know what the scan changed. Work for single items belongs into
    /// an <see cref="Scanning.IPostProcessingJobHandler"/>, which runs for new and changed items after the scan. Work that
    /// changes what is stored about a library belongs into an <see cref="Scanning.IScanAggregator"/>.
    /// </remarks>
    [Obsolete("Implement IPostProcessingJobHandler for work on single items, or IScanAggregator for work on a whole library.")]
    public interface ILibraryPostScanTask
    {
        /// <summary>
        /// Runs the specified progress.
        /// </summary>
        /// <param name="progress">The progress.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>Task.</returns>
        Task Run(IProgress<double> progress, CancellationToken cancellationToken);
    }
}
