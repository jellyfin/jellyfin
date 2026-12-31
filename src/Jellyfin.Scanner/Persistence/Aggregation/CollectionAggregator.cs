using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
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
    private readonly IItemRepository _itemRepository;

    // The collections of new and changed movies, for each scan that is not about whole libraries. Stage 4 handles one subtree after the
    // other.
    private readonly ConditionalWeakTable<ScanRequest, HashSet<string>> _changedCollections = new();
    private readonly ILogger<CollectionAggregator> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="CollectionAggregator"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="collectionManager">The collection manager.</param>
    /// <param name="itemRepository">The item repository.</param>
    /// <param name="logger">The logger.</param>
    public CollectionAggregator(ILibraryManager libraryManager, ICollectionManager collectionManager, IItemRepository itemRepository, ILogger<CollectionAggregator> logger)
    {
        _libraryManager = libraryManager;
        _collectionManager = collectionManager;
        _itemRepository = itemRepository;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "Collections";

    /// <inheritdoc />
    public int Order => 10;

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PersistenceOperation>> AggregateSubtreeAsync(PersistencePlan plan, ScanRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(request);

        if (!IsOfLibraries(request))
        {
            _changedCollections.GetOrCreateValue(request).UnionWith(plan.Operations
                .Where(o => o.Kind != PersistenceOperationKind.Delete)
                .Where(o => o.Item is Movie movie && !string.Equals(movie.CollectionName, (o.Previous as Movie)?.CollectionName, StringComparison.Ordinal))
                .Select(o => ((Movie)o.Item!).CollectionName)
                .Where(n => !string.IsNullOrEmpty(n)));
        }

        return ValueTask.FromResult<IReadOnlyList<PersistenceOperation>>([]);
    }

    /// <inheritdoc />
    public async ValueTask<PersistencePlan?> CompleteScanAsync(ScanResult result, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);

        var collections =
            result.Status != ScanStatus.Completed ? [] :
            IsOfLibraries(result.Request) ? GetCollections() :
            _changedCollections.TryGetValue(result.Request, out var names) ? GetCollections(names) :
            [];
        if (collections.Count == 0)
        {
            return null;
        }

        var boxSets = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.BoxSet],
            CollapseBoxSetItems = false,
            Recursive = true,
            Name = collections.Count == 1 ? collections.Keys.First() : null
        });
        foreach (var (name, movieIds) in collections)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await AddAsync(name, movieIds, boxSets.OfType<BoxSet>().FirstOrDefault(b => string.Equals(b.Name, name, StringComparison.Ordinal))).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Error updating collection {CollectionName}", name);
            }
        }

        return null;
    }

    private static bool IsOfLibraries(ScanRequest request) => request.Mode is ScanMode.ScanAll or ScanMode.ScanChanged;

    private IEnumerable<BaseItem> GetFolders() => _libraryManager.RootFolder.Children.Where(l => _libraryManager.GetLibraryOptions(l).AutomaticallyAddToCollection);

    private Dictionary<string, HashSet<Guid>> GetCollections()
        => GetFolders()
            .SelectMany(l => _libraryManager.GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.Movie], IsVirtualItem = false, Parent = l, Recursive = true }))
            .OfType<Movie>()
            .Where(m => !string.IsNullOrEmpty(m.CollectionName) && !m.PrimaryVersionId.HasValue)
            .GroupBy(m => m.CollectionName, m => m.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToHashSet());

    // Without loading all movies.
    private Dictionary<string, HashSet<Guid>> GetCollections(HashSet<string> names)
    {
        var folderIds = names.Count == 0 ? [] : GetFolders().Select(f => f.Id).ToList();
        return folderIds.Count == 0
            ? []
            : names.Select(n => (Name: n, MovieIds: _itemRepository.GetMoviesOfCollection(n, folderIds).ToHashSet())).Where(c => c.MovieIds.Count > 0).ToDictionary(c => c.Name, c => c.MovieIds);
    }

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
