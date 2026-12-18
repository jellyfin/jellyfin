using System;
using System.Collections.Generic;
using System.Threading;
using Jellyfin.Scanner.FileScan.Delta;

namespace Jellyfin.Scanner.Placeholders;

/// <summary>
/// Stand-in for <see cref="IKnownFileIndex"/> until the repository can list known files (card S4.2).
/// </summary>
/// <remarks>
/// It throws instead of returning nothing, because an empty list would make every file of a library look new.
/// </remarks>
[ScannerPlaceholder]
internal sealed class PlaceholderKnownFileIndex : IKnownFileIndex
{
    /// <inheritdoc />
    public IAsyncEnumerable<KnownFile> GetKnownFilesAsync(Guid libraryId, CancellationToken cancellationToken)
        => throw new NotSupportedException("The repository cannot list known files yet.");
}
