using System;
using System.Threading;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// Helps to use an <see cref="ILibraryScanner"/>.
/// </summary>
public static class LibraryScannerExtensions
{
    /// <summary>
    /// Throws if a scan did not finish, for callers that expect an exception instead of a result.
    /// </summary>
    /// <param name="result">The result of the scan.</param>
    /// <param name="cancellationToken">The token the scan was started with.</param>
    /// <exception cref="OperationCanceledException">The scan was cancelled.</exception>
    /// <exception cref="InvalidOperationException">The scan failed.</exception>
    public static void ThrowIfNotCompleted(this ScanResult result, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);

        switch (result.Status)
        {
            case ScanStatus.Cancelled:
                throw new OperationCanceledException("The library scan was cancelled", cancellationToken);
            case ScanStatus.Failed:
                throw new InvalidOperationException("The library scan failed", result.Error);
        }
    }
}
