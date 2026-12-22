using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Persistence.Aggregation;

/// <summary>
/// Puts movies of the same series into a collection, in libraries that ask for it.
/// </summary>
/// <remarks>
/// Collections are not part of the library they are made of and have a folder of their own. So they are left to the collection
/// manager, which stores them itself and tells others about them, instead of being returned as something to write.
/// </remarks>
internal sealed class CollectionAggregator : IScanAggregator
{
    private readonly ILibraryManager _libraryManager;
    private readonly ICollectionManager _collectionManager;
    private readonly ILogger<CollectionAggregator> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="CollectionAggregator"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="collectionManager">The collection manager.</param>
    /// <param name="logger">The logger.</param>
    public CollectionAggregator(ILibraryManager libraryManager, ICollectionManager collectionManager, ILogger<CollectionAggregator> logger)
    {
        _libraryManager = libraryManager;
        _collectionManager = collectionManager;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "Collections";

    /// <inheritdoc />
    public int Order => 10;

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PersistenceOperation>> AggregateSubtreeAsync(PersistencePlan plan, ScanRequest request, CancellationToken cancellationToken)
        => ValueTask.FromResult<IReadOnlyList<PersistenceOperation>>([]);

    /// <inheritdoc />
    public async ValueTask<PersistencePlan?> CompleteScanAsync(ScanResult result, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);

        var collections = result.Status != ScanStatus.Completed
            ? []
            : GetMovies()
                .Where(m => !string.IsNullOrEmpty(m.CollectionName) && !m.PrimaryVersionId.HasValue)
                .GroupBy(m => m.CollectionName, m => m.Id, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.ToHashSet());
        if (collections.Count == 0)
        {
            return null;
        }

        var boxSets = _libraryManager.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.BoxSet], CollapseBoxSetItems = false, Recursive = true });
        foreach (var (name, movieIds) in collections)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await AddAsync(name, movieIds, boxSets.OfType<BoxSet>().FirstOrDefault(b => string.Equals(b.Name, name, StringComparison.Ordinal))).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Error updating collection {CollectionName}", name);
            }
        }

        return null;
    }

    private IEnumerable<Movie> GetMovies()
        => _libraryManager.RootFolder.Children
            .Where(l => _libraryManager.GetLibraryOptions(l).AutomaticallyAddToCollection)
            .SelectMany(l => _libraryManager.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.Movie], IsVirtualItem = false, Parent = l, Recursive = true }))
            .OfType<Movie>();

    private async Task AddAsync(string name, HashSet<Guid> movieIds, BoxSet? collection)
    {
        if (collection is null)
        {
            // One movie does not make a collection.
            if (movieIds.Count < 2)
            {
                return;
            }

            collection = await _collectionManager.CreateCollectionAsync(new CollectionCreationOptions { Name = name }).ConfigureAwait(false);
        }

        await _collectionManager.AddToCollectionAsync(collection.Id, movieIds).ConfigureAwait(false);
    }
}
