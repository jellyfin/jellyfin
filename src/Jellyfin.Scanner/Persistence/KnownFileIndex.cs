using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.FileScan.Delta;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Persistence;

/// <summary>
/// Reads the known files and containers from the item repository.
/// </summary>
internal sealed class KnownFileIndex : IKnownFileIndex
{
    private readonly IItemRepository _itemRepository;

    /// <summary>
    /// Initializes a new instance of the <see cref="KnownFileIndex"/> class.
    /// </summary>
    /// <param name="itemRepository">The item repository.</param>
    public KnownFileIndex(IItemRepository itemRepository)
    {
        _itemRepository = itemRepository;
    }

    /// <inheritdoc />
    public IAsyncEnumerable<KnownFile> GetKnownFilesAsync(Guid libraryId, FolderScope? scope, CancellationToken cancellationToken)
        => _itemRepository.GetKnownFilesAsync(libraryId, scope, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<KnownFolder>> GetKnownFoldersAsync(Guid libraryId, FolderScope? scope, CancellationToken cancellationToken)
        => _itemRepository.GetKnownFoldersAsync(libraryId, scope, cancellationToken);
}
