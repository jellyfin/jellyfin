using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// Helps to use an <see cref="ILibraryScanner"/>.
/// </summary>
public static class LibraryScannerExtensions
{
    /// <summary>
    /// Gets the progress of the scan that refreshes a library. Scans of single paths or items in it do not count.
    /// </summary>
    /// <param name="scans">The scans, from <see cref="ILibraryScanner.GetScans"/>.</param>
    /// <param name="library">The library.</param>
    /// <returns>The progress, or <c>null</c> if the library is not being refreshed or nothing was reported yet.</returns>
    public static ScanProgress? GetProgress(this IEnumerable<ActiveScan> scans, CollectionFolder library)
    {
        ArgumentNullException.ThrowIfNull(scans);
        ArgumentNullException.ThrowIfNull(library);

        // There is never more than one, because a library is only scanned once at a time.
        return scans.FirstOrDefault(s => s.StartedUtc is not null && s.Request.Mode switch
        {
            ScanMode.ScanPaths => false,
            ScanMode.EnrichMetadata or ScanMode.EnrichImages => s.Request.ItemIds.Any(library.PhysicalFolderIds.Contains),
            _ => s.LibraryIds.Contains(library.Id)
        })?.Progress;
    }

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
