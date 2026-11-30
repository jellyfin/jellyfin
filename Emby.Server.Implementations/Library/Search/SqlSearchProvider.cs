#pragma warning disable RS0030 // Do not use banned APIs
#pragma warning disable CA1862 // Use the 'StringComparison' method overloads to perform case-insensitive string comparisons

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Model.Configuration;
using Microsoft.EntityFrameworkCore;

namespace Emby.Server.Implementations.Library.Search;

/// <summary>
/// Built-in SQL-based search provider that queries the library database directly.
/// </summary>
public class SqlSearchProvider : IInternalSearchProvider
{
    private const int DefaultSearchLimit = 100;
    private const float ExactMatchScore = 100f;
    private const float PrefixMatchScore = 80f;
    private const float WordPrefixMatchScore = 75f;
    private const float ContainsMatchScore = 50f;
    private const int MinRestrictedChunkSize = 500;
    private const int MaxRestrictedChunkSize = 20000;

    // People, genres, studios and artists: visible only through the items behind the name.
    private static readonly BaseItemKind[] _byNameKinds =
    [
        BaseItemKind.Person,
        BaseItemKind.Genre,
        BaseItemKind.MusicGenre,
        BaseItemKind.MusicArtist,
        BaseItemKind.Studio
    ];

    private static readonly Guid _placeholderId = Guid.Parse("00000000-0000-0000-0000-000000000001");

    private readonly IDbContextFactory<JellyfinDbContext> _dbProvider;
    private readonly IItemTypeLookup _itemTypeLookup;
    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly IItemQueryHelpers _queryHelpers;
    private readonly IServerConfigurationManager _configurationManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="SqlSearchProvider"/> class.
    /// </summary>
    /// <param name="dbProvider">The database context factory.</param>
    /// <param name="itemTypeLookup">The item type lookup.</param>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="userManager">The user manager.</param>
    /// <param name="queryHelpers">The shared item query helpers.</param>
    /// <param name="configurationManager">The configuration manager.</param>
    public SqlSearchProvider(
        IDbContextFactory<JellyfinDbContext> dbProvider,
        IItemTypeLookup itemTypeLookup,
        ILibraryManager libraryManager,
        IUserManager userManager,
        IItemQueryHelpers queryHelpers,
        IServerConfigurationManager configurationManager)
    {
        _dbProvider = dbProvider;
        _itemTypeLookup = itemTypeLookup;
        _libraryManager = libraryManager;
        _userManager = userManager;
        _queryHelpers = queryHelpers;
        _configurationManager = configurationManager;
    }

    /// <summary>
    /// Gets or sets the number of matching people, genres, studios and artists above which a search for a
    /// user with content restrictions reads the ranked candidates and checks access in chunks.
    /// </summary>
    internal int ChunkedSearchNameThreshold { get; set; } = 20000;

    /// <inheritdoc/>
    public string Name => "Database";

    /// <inheritdoc/>
    public MetadataPluginType Type => MetadataPluginType.SearchProvider;

    /// <inheritdoc/>
    public int Priority => 100; // Low priority - runs as fallback

    /// <inheritdoc/>
    public bool CanSearch(SearchProviderQuery query)
    {
        // SQL search can always handle any query
        return true;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<SearchResult>> SearchAsync(SearchProviderQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentException.ThrowIfNullOrWhiteSpace(query.SearchTerm);

        var rawSearchTerm = query.SearchTerm.Trim().RemoveDiacritics();
        if (string.IsNullOrEmpty(rawSearchTerm))
        {
            return [];
        }

        var cleanSearchTerm = rawSearchTerm.GetCleanValue();
        if (string.IsNullOrEmpty(cleanSearchTerm))
        {
            return [];
        }

        var cleanPrefix = cleanSearchTerm + " ";
        // OriginalTitle is stored mixed-case and isn't pre-normalized like CleanName,
        // so match it via a case-insensitive LIKE rather than a per-row case conversion
        // that may not translate to SQL on every provider.
        var likeOriginal = $"%{rawSearchTerm}%";

        // Great benefit for users with metadata in non-latin script
        // since SortName is among other things stored transliterated.
        var sortNameShape = BaseItem.GetSortName(rawSearchTerm, true, _configurationManager.Configuration);
        var likeSortName = string.IsNullOrWhiteSpace(sortNameShape) ? null : $"%{sortNameShape}%";

        var limit = query.Limit ?? DefaultSearchLimit;

        var user = GetRestrictedUser(query);
        if (user is not null && await HasManyNameCandidatesAsync(cleanSearchTerm, cancellationToken).ConfigureAwait(false))
        {
            return await SearchRestrictedAsync(query, user, cleanSearchTerm, cleanPrefix, likeOriginal, likeSortName, limit, cancellationToken).ConfigureAwait(false);
        }

        var dbContext = await _dbProvider.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (dbContext.ConfigureAwait(false))
        {
            var dbQuery = BuildCandidateQuery(dbContext, query, cleanSearchTerm, likeOriginal, likeSortName);
            dbQuery = ApplyUserAccessFilter(dbContext, dbQuery, query);
            dbQuery = ExcludeVersionsOfMatchedPrimaries(dbQuery);

            return await Score(dbQuery, cleanSearchTerm, cleanPrefix)
                .Take(limit)
                .Select(x => new SearchResult(x.Id, x.Score))
                .ToArrayAsync(cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Searches for a user with content restrictions (library, tag or parental limits).
    /// </summary>
    /// <remarks>
    /// The access filter is expensive per row for such a user: a person, genre or studio is only
    /// visible when one of the items behind its name is, and with allowed tags most are not, so
    /// every name match walks all its credits. Filtering every candidate before sorting therefore
    /// costs the most on short terms, which match the most rows. Instead the candidates are scored
    /// and sorted without the access filter, read in that order, and the access filter runs on
    /// growing chunks of ids until <paramref name="limit"/> visible results are found. The result is
    /// the same as filtering first, because the order of the visible candidates does not change.
    /// </remarks>
    private async Task<IReadOnlyList<SearchResult>> SearchRestrictedAsync(
        SearchProviderQuery query,
        User user,
        string cleanSearchTerm,
        string cleanPrefix,
        string likeOriginal,
        string? likeSortName,
        int limit,
        CancellationToken cancellationToken)
    {
        if (limit <= 0)
        {
            return [];
        }

        var results = new List<SearchResult>(Math.Min(limit, DefaultSearchLimit));

        var accessFilter = SearchQueryAccessFilter.Build(user, query, _libraryManager);

        var dbContext = await _dbProvider.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (dbContext.ConfigureAwait(false))
        {
            // Ranked candidates, read one page per chunk so neither the list nor an open reader grows with the
            // library. Each page re-runs the ranking, which costs one scan; most searches need two or three.
            var ranked = Score(BuildCandidateQuery(dbContext, query, cleanSearchTerm, likeOriginal, likeSortName), cleanSearchTerm, cleanPrefix);

            // The candidates the regular path would keep, for the alternate-version check below.
            var matched = _queryHelpers.ApplyAccessFiltering(
                dbContext,
                BuildCandidateQuery(dbContext, query, cleanSearchTerm, likeOriginal, likeSortName),
                accessFilter);

            // A chunk only holds candidates, so it needs the access filter and the version check, not
            // the search filters again.
            IQueryable<BaseItemEntity> Visible(List<Guid> ids)
                => _queryHelpers.ApplyAccessFiltering(dbContext, dbContext.BaseItems.AsNoTracking().Where(e => ids.Contains(e.Id)), accessFilter)
                    .Where(e => e.PrimaryVersionId == null || !matched.Any(p => p.Id == e.PrimaryVersionId));

            var chunkSize = (int)Math.Clamp(limit * 5L, MinRestrictedChunkSize, MaxRestrictedChunkSize);
            var start = 0;
            while (true)
            {
                var chunk = await ranked.Skip(start).Take(chunkSize).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (chunk.Count == 0)
                {
                    break;
                }

                await AddVisibleAsync(Visible, chunk, results, limit, cancellationToken).ConfigureAwait(false);
                if (results.Count >= limit || chunk.Count < chunkSize)
                {
                    break;
                }

                // Every check pays a fixed cost for the access filter's own lookups, so size the next
                // chunk from the share of visible candidates seen so far rather than growing blindly.
                start += chunk.Count;
                var needed = limit - results.Count;
                var estimate = results.Count == 0
                    ? (long)chunkSize * 8
                    : (long)Math.Ceiling(needed * 1.5 * start / results.Count);
                chunkSize = (int)Math.Clamp(estimate, chunkSize, MaxRestrictedChunkSize);
            }
        }

        return results;
    }

    private static async Task AddVisibleAsync(
        Func<List<Guid>, IQueryable<BaseItemEntity>> visible,
        List<ScoredId> chunk,
        List<SearchResult> results,
        int limit,
        CancellationToken cancellationToken)
    {
        var ids = chunk.Select(c => c.Id).ToList();
        var visibleIds = await visible(ids)
            .Select(e => e.Id)
            .ToHashSetAsync(cancellationToken)
            .ConfigureAwait(false);

        foreach (var candidate in chunk)
        {
            if (results.Count >= limit)
            {
                return;
            }

            if (visibleIds.Contains(candidate.Id))
            {
                results.Add(new SearchResult(candidate.Id, candidate.Score));
            }
        }
    }

    /// <summary>
    /// Tells whether the term matches so many people, genres, studios or artists that checking access on
    /// every one of them would dominate the search. Below the threshold, filtering first is cheaper than
    /// reading the candidates and checking them in chunks.
    /// </summary>
    private async Task<bool> HasManyNameCandidatesAsync(string cleanSearchTerm, CancellationToken cancellationToken)
    {
        var byNameTypes = _byNameKinds.Select(k => _itemTypeLookup.BaseItemKindNames[k]!).ToList();
        var dbContext = await _dbProvider.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (dbContext.ConfigureAwait(false))
        {
            // An estimate is enough here, so match on the name alone and leave the other search filters out:
            // they cost a LIKE per row on the whole table.
            var count = await dbContext.BaseItems
                .Where(e => byNameTypes.Contains(e.Type) && e.CleanName!.Contains(cleanSearchTerm))
                .Take(ChunkedSearchNameThreshold + 1)
                .CountAsync(cancellationToken)
                .ConfigureAwait(false);
            return count > ChunkedSearchNameThreshold;
        }
    }

    private IQueryable<BaseItemEntity> BuildCandidateQuery(
        JellyfinDbContext dbContext,
        SearchProviderQuery query,
        string cleanSearchTerm,
        string likeOriginal,
        string? likeSortName)
    {
        // Lightweight projection: select only what's needed to score and identify items.
        var dbQuery = dbContext.BaseItems
            .AsNoTracking()
            .Where(e => e.Id != _placeholderId)
            .Where(e => !e.IsVirtualItem);

        if (likeSortName is null)
        {
            dbQuery = dbQuery
                .Where(e => e.CleanName!.Contains(cleanSearchTerm)
                    || (e.OriginalTitle != null && EF.Functions.Like(e.OriginalTitle, likeOriginal)));
        }
        else
        {
            dbQuery = dbQuery
                .Where(e => e.CleanName!.Contains(cleanSearchTerm)
                    || (e.OriginalTitle != null && EF.Functions.Like(e.OriginalTitle, likeOriginal))
                    || (e.SortName != null && EF.Functions.Like(e.SortName, likeSortName)));
        }

        dbQuery = ApplyTypeFilter(dbQuery, query.IncludeItemTypes, query.ExcludeItemTypes);
        dbQuery = ApplyMediaTypeFilter(dbQuery, query.MediaTypes);
        return ApplyParentFilter(dbContext, dbQuery, query.ParentId);
    }

    /// <summary>
    /// Scores and orders the candidates. The ternary translates to a CASE WHEN. CleanName is the
    /// pre-normalized (lowercase, diacritic-stripped) form, so the score is computed against it
    /// directly without any per-row case conversion. Items that match only via OriginalTitle fall
    /// through to the Contains tier. The tie-break by Id keeps the order deterministic, so an
    /// OrderBy + Take satisfies EF Core's row-limiting-with-OrderBy requirement.
    /// </summary>
    private static IOrderedQueryable<ScoredId> Score(IQueryable<BaseItemEntity> query, string cleanSearchTerm, string cleanPrefix)
    {
        return query
            .Select(e => new ScoredId
            {
                Id = e.Id,
                Score =
                    (e.CleanName == cleanSearchTerm) ? ExactMatchScore
                    : e.CleanName!.StartsWith(cleanSearchTerm) ? PrefixMatchScore
                    : e.CleanName!.Contains(cleanPrefix) ? WordPrefixMatchScore
                    : ContainsMatchScore
            })
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Id);
    }

    private User? GetRestrictedUser(SearchProviderQuery query)
    {
        var userId = query.UserId;
        if (!userId.HasValue || userId.Value.IsEmpty())
        {
            return null;
        }

        var user = _userManager.GetUserById(userId.Value);
        return user is not null && user.HasContentRestrictions() ? user : null;
    }

    private IQueryable<BaseItemEntity> ApplyTypeFilter(
        IQueryable<BaseItemEntity> query,
        BaseItemKind[] includeItemTypes,
        BaseItemKind[] excludeItemTypes)
    {
        if (includeItemTypes.Length > 0)
        {
            var includeTypeNames = MapKindsToTypeNames(includeItemTypes);
            if (includeTypeNames.Count > 0)
            {
                query = query.Where(e => includeTypeNames.Contains(e.Type));
            }
        }
        else if (excludeItemTypes.Length > 0)
        {
            var excludeTypeNames = MapKindsToTypeNames(excludeItemTypes);
            if (excludeTypeNames.Count > 0)
            {
                query = query.Where(e => !excludeTypeNames.Contains(e.Type));
            }
        }

        return query;
    }

    private static IQueryable<BaseItemEntity> ApplyMediaTypeFilter(
        IQueryable<BaseItemEntity> query,
        MediaType[] mediaTypes)
    {
        if (mediaTypes.Length == 0)
        {
            return query;
        }

        var mediaTypeNames = mediaTypes.Select(m => m.ToString()).ToArray();
        return query.Where(e => e.MediaType != null && mediaTypeNames.Contains(e.MediaType));
    }

    private static IQueryable<BaseItemEntity> ApplyParentFilter(
        JellyfinDbContext context,
        IQueryable<BaseItemEntity> query,
        Guid? parentId)
    {
        if (!parentId.HasValue || parentId.Value.IsEmpty())
        {
            return query;
        }

        var pid = parentId.Value;
        var descendantIds = context.AncestorIds
            .Where(a => a.ParentItemId == pid)
            .Select(a => a.ItemId);
        return query.Where(e => e.ParentId == pid || descendantIds.Contains(e.Id));
    }

    private static IQueryable<BaseItemEntity> ExcludeVersionsOfMatchedPrimaries(IQueryable<BaseItemEntity> query)
    {
        var matched = query;
        return query.Where(e => e.PrimaryVersionId == null || !matched.Any(p => p.Id == e.PrimaryVersionId));
    }

    private IQueryable<BaseItemEntity> ApplyUserAccessFilter(
        JellyfinDbContext dbContext,
        IQueryable<BaseItemEntity> query,
        SearchProviderQuery searchQuery)
    {
        var userId = searchQuery.UserId;
        if (!userId.HasValue || userId.Value.IsEmpty())
        {
            return query;
        }

        var user = _userManager.GetUserById(userId.Value);
        if (user is null)
        {
            return query;
        }

        var accessFilter = SearchQueryAccessFilter.Build(user, searchQuery, _libraryManager);
        return _queryHelpers.ApplyAccessFiltering(dbContext, query, accessFilter);
    }

    private List<string> MapKindsToTypeNames(BaseItemKind[] kinds)
    {
        var list = new List<string>(kinds.Length);
        foreach (var kind in kinds)
        {
            if (_itemTypeLookup.BaseItemKindNames.TryGetValue(kind, out var name) && name is not null)
            {
                list.Add(name);
            }
        }

        return list;
    }

    private sealed class ScoredId
    {
        public Guid Id { get; init; }

        public float Score { get; init; }
    }
}
