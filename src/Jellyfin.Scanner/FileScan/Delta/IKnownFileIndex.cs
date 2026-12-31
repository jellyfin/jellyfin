using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.FileScan.Delta;

/// <summary>
/// Reads the media files and containers that the database knows for a library.
/// </summary>
/// <remarks>
/// Implemented on top of the repository by card S4.2, outside the <c>FileScan</c> namespace, which must not touch the
/// database. The files must contain every path that Stage 1 can find again, including extras, alternate versions and
/// the additional parts of a stacked video, and must not contain folders that only group items, such as a series:
/// those are never found by Stage 1 and would be reported as removed.
/// </remarks>
internal interface IKnownFileIndex
{
    /// <summary>
    /// Gets the known files of a library.
    /// </summary>
    /// <param name="libraryId">The library ID.</param>
    /// <param name="scope">Limits the files to a folder. A few from elsewhere can still be there.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The known files of all roots of the library.</returns>
    IAsyncEnumerable<KnownFile> GetKnownFilesAsync(Guid libraryId, FolderScope? scope, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the known containers of a library, such as series and albums.
    /// </summary>
    /// <param name="libraryId">The library ID.</param>
    /// <param name="scope">Limits the containers to a folder, or <c>null</c> to get those without one as well. A few from elsewhere can
    /// still be there.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The containers.</returns>
    Task<IReadOnlyList<KnownFolder>> GetKnownFoldersAsync(Guid libraryId, FolderScope? scope, CancellationToken cancellationToken);
}
