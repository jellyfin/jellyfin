using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Scanning.Model;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// Stage 2: sees what a file was identified as, and can change it.
/// </summary>
/// <remarks>
/// It is only called for files that were identified as something. To identify other files, use an
/// <see cref="IFileClassificationProvider"/>. It can be called more than once for the same file, because what a file is can
/// depend on the files next to it.
/// </remarks>
public interface IIdentificationInterceptor : IScanInterceptor
{
    /// <summary>
    /// Sees the result for a file.
    /// </summary>
    /// <param name="result">The result, with the best candidate first. There is always at least one.</param>
    /// <param name="context">The scan context.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>
    /// The result to go on with, for the same file, or <c>null</c> to leave the file out of this scan. If it is already in the
    /// library, it stays there as it is.
    /// </returns>
    ValueTask<IdentificationResult?> InterceptAsync(IdentificationResult result, ScanContext context, CancellationToken cancellationToken);
}
