using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Scanning.Model;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// Stage 1: sees each file after it was compared with the database, and can change what the scan does with it.
/// </summary>
/// <remarks>
/// This includes files that did not change. Set <see cref="ScannedFile.NeedsRefresh"/> to let one of them go through the next
/// stages anyway. Files that are gone are not included. To keep files out of the library altogether, use an
/// <see cref="IScanIgnoreRule"/>.
/// </remarks>
public interface IFileScanInterceptor : IScanInterceptor
{
    /// <summary>
    /// Sees a file.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <param name="context">The scan context.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>
    /// The file to go on with, with the same path, or <c>null</c> to leave it out of this scan. If it is already in the library,
    /// it stays there as it is.
    /// </returns>
    ValueTask<ScannedFile?> InterceptAsync(ScannedFile file, ScanContext context, CancellationToken cancellationToken);
}
