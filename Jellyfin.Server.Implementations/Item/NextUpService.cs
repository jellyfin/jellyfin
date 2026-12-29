#pragma warning disable RS0030 // Do not use banned APIs

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Persistence;
using Microsoft.EntityFrameworkCore;
using BaseItemDto = MediaBrowser.Controller.Entities.BaseItem;

namespace Jellyfin.Server.Implementations.Item;

/// <summary>
/// Provides next-up episode query operations.
/// </summary>
public class NextUpService : INextUpService
{
    private static readonly string[] SeriesProviders = ["tvdb", "imdb", "custom"];

    private readonly IDbContextFactory<JellyfinDbContext> _dbProvider;
    private readonly IItemTypeLookup _itemTypeLookup;
    private readonly IItemQueryHelpers _queryHelpers;

    /// <summary>
    /// Initializes a new instance of the <see cref="NextUpService"/> class.
    /// </summary>
    /// <param name="dbProvider">The database context factory.</param>
    /// <param name="itemTypeLookup">The item type lookup.</param>
    /// <param name="queryHelpers">The shared query helpers.</param>
    public NextUpService(
        IDbContextFactory<JellyfinDbContext> dbProvider,
        IItemTypeLookup itemTypeLookup,
        IItemQueryHelpers queryHelpers)
    {
        _dbProvider = dbProvider;
        _itemTypeLookup = itemTypeLookup;
        _queryHelpers = queryHelpers;
    }

    /// <inheritdoc />
    public IReadOnlyList<string> GetNextUpSeriesKeys(InternalItemsQuery filter, DateTime dateCutoff)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(filter.User);

        using var context = _dbProvider.CreateDbContext();

        var query = context.BaseItems
            .AsNoTracking()
            .Where(i => filter.TopParentIds.Contains(i.TopParentId!.Value))
            .Where(i => i.Type == _itemTypeLookup.BaseItemKindNames[BaseItemKind.Episode])
            .Join(
                context.UserData.AsNoTracking().Where(e => e.ItemId != EF.Constant(BaseItemRepository.PlaceholderId)),
                i => new { UserId = filter.User.Id, ItemId = i.Id },
                u => new { u.UserId, u.ItemId },
                (entity, data) => new { Item = entity, UserData = data })
            .GroupBy(g => g.Item.SeriesPresentationUniqueKey)
            .Select(g => new { g.Key, LastPlayedDate = g.Max(u => u.UserData.LastPlayedDate) })
            .Where(g => g.Key != null && g.LastPlayedDate != null && g.LastPlayedDate >= dateCutoff)
            .OrderByDescending(g => g.LastPlayedDate)
            .Select(g => new { Key = g.Key!, Date = g.LastPlayedDate!.Value });

        if (filter.Limit.HasValue)
        {
            query = query.Take(filter.Limit.Value);
        }

        var detached = GetDetachedHistory(context, filter, dateCutoff);
        if (detached.Count == 0)
        {
            return query.Select(x => x.Key).ToArray();
        }

        var dates = query.ToDictionary(x => x.Key, x => x.Date);
        foreach (var (key, position) in detached)
        {
            if (position.Date > dates.GetValueOrDefault(key))
            {
                dates[key] = position.Date;
            }
        }

        var keys = dates.OrderByDescending(x => x.Value).Take(filter.Limit ?? int.MaxValue).Select(x => x.Key);
        return new SeriesKeys(keys.ToArray(), filter.User.Id, detached);
    }

    private Dictionary<string, (int Season, int Episode, DateTime Date)> GetDetachedHistory(
        JellyfinDbContext context, InternalItemsQuery filter, DateTime dateCutoff)
    {
        var history = context.UserData.AsNoTracking()
            .Where(u => u.ItemId == EF.Constant(BaseItemRepository.PlaceholderId) && u.UserId == filter.User!.Id)
            .Where(u => u.Played && u.LastPlayedDate >= dateCutoff)
            .Select(u => new { u.CustomDataKey, u.LastPlayedDate });

        // Episode.GetUserDataKeys appends the season and episode as two three-digit numbers.
        // The remaining prefix identifies a series, not necessarily its presentation key.
        var byIdentity = new Dictionary<string, List<(int Season, int Episode, DateTime Date)>>();
        foreach (var row in history)
        {
            var key = row.CustomDataKey;
            if (key.Length <= 6 || Guid.TryParseExact(key, "D", out _)
                || !int.TryParse(key.AsSpan(key.Length - 6, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var season)
                || !int.TryParse(key.AsSpan(key.Length - 3), NumberStyles.None, CultureInfo.InvariantCulture, out var episode)
                || season == 0 || episode == 0)
            {
                continue;
            }

            var identity = key[..^6];
            if (!byIdentity.TryGetValue(identity, out var positions))
            {
                positions = [];
                byIdentity[identity] = positions;
            }

            positions.Add((season, episode, row.LastPlayedDate!.Value));
        }

        var result = new Dictionary<string, (int Season, int Episode, DateTime Date)>();
        if (byIdentity.Count == 0 || filter.TopParentIds.Length == 0)
        {
            return result;
        }

        var identities = byIdentity.Keys.ToArray();
        var ids = identities.Select(k => Guid.TryParseExact(k, "D", out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .ToArray();
        var series = context.BaseItems.AsNoTracking()
            .Where(s => s.Type == _itemTypeLookup.BaseItemKindNames[BaseItemKind.Series] && s.PresentationUniqueKey != null);
#pragma warning disable CA1304, CA1311 // EF translates parameterless ToLower to SQL LOWER.
        var local = series
            .Where(s => EF.Parameter(ids).Contains(s.Id))
            .Select(s => new { Identity = s.Id.ToString().ToLower(), s.TopParentId, s.PresentationUniqueKey });
        var providers = series
            .SelectMany(s => s.Provider!, (s, p) => new { Series = s, Provider = p })
            .Where(x => EF.Parameter(identities).Contains(x.Provider.ProviderValue))
            .Where(x => SeriesProviders.Contains(x.Provider.ProviderId.ToLower()))
            .Select(x => new { Identity = x.Provider.ProviderValue, x.Series.TopParentId, x.Series.PresentationUniqueKey });
#pragma warning restore CA1304, CA1311

        var resets = context.CustomItemDisplayPreferences.AsNoTracking()
            .Where(p => p.UserId == filter.User!.Id && p.Client == "Jellyfin.NextUp" && p.Key == "ResetAt")
            .Join(series, p => p.ItemId, s => s.Id, (p, s) => new { s.PresentationUniqueKey, p.Value })
            .AsEnumerable()
            .GroupBy(p => p.PresentationUniqueKey!)
            .ToDictionary(g => g.Key, g => g.Max(p =>
                DateTime.TryParseExact(p.Value, "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var reset) ? reset : DateTime.MinValue));

        // Detached provider keys carry no library ID. Never guess between distinct presentations.
        foreach (var group in local.Concat(providers).AsEnumerable().GroupBy(x => x.Identity))
        {
            var key = group.First().PresentationUniqueKey!;
            if (!byIdentity.TryGetValue(group.Key, out var positions)
                || group.Any(x => x.PresentationUniqueKey != key || !x.TopParentId.HasValue || !filter.TopParentIds.Contains(x.TopParentId.Value)))
            {
                continue;
            }

            var reset = resets.GetValueOrDefault(key);
            foreach (var position in positions)
            {
                if (position.Date > reset && position.CompareTo(result.GetValueOrDefault(key)) > 0)
                {
                    result[key] = position;
                }
            }
        }

        return result;
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, NextUpEpisodeBatchResult> GetNextUpEpisodesBatch(
        InternalItemsQuery filter,
        IReadOnlyList<string> seriesKeys,
        bool includeSpecials,
        bool includeWatchedForRewatching)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(filter.User);

        if (seriesKeys.Count == 0)
        {
            return new Dictionary<string, NextUpEpisodeBatchResult>();
        }

        _queryHelpers.PrepareFilterQuery(filter);
        using var context = _dbProvider.CreateDbContext();

        var userId = filter.User.Id;
        var episodeTypeName = _itemTypeLookup.BaseItemKindNames[BaseItemKind.Episode];

        var lastWatchedBase = context.BaseItems
            .AsNoTracking()
            .Where(e => e.Type == episodeTypeName)
            .Where(e => e.SeriesPresentationUniqueKey != null && seriesKeys.Contains(e.SeriesPresentationUniqueKey))
            .Where(e => e.ParentIndexNumber != 0)
            .Where(DescendantQueryHelper.IsPlayedBy(userId));
        lastWatchedBase = _queryHelpers.ApplyAccessFiltering(context, lastWatchedBase, filter);

        // Use lightweight projection + client-side dedup to avoid the correlated scalar subquery
        // per group that EF generates for GroupBy+OrderByDescending+FirstOrDefault.
        var allPlayedLite = lastWatchedBase
            .Select(e => new
            {
                e.Id,
                e.SeriesPresentationUniqueKey,
                e.ParentIndexNumber,
                e.IndexNumber
            })
            .ToList();

        var lastWatchedInfo = allPlayedLite
            .OrderByDescending(e => e.ParentIndexNumber)
            .ThenByDescending(e => e.IndexNumber)
            .DistinctBy(e => e.SeriesPresentationUniqueKey)
            .ToDictionary(e => e.SeriesPresentationUniqueKey!, e => e.Id);

        Dictionary<string, Guid> lastWatchedByDateInfo = new();
        if (includeWatchedForRewatching)
        {
            var lastWatchedByDateBase = context.BaseItems
                .AsNoTracking()
                .Where(e => e.Type == episodeTypeName)
                .Where(e => e.SeriesPresentationUniqueKey != null && seriesKeys.Contains(e.SeriesPresentationUniqueKey))
                .Where(e => e.ParentIndexNumber != 0);
            lastWatchedByDateBase = _queryHelpers.ApplyAccessFiltering(context, lastWatchedByDateBase, filter);

            // Use an explicit Join (INNER JOIN) instead of SelectMany on a collection navigation.
            // SelectMany on UserData with a correlated Where would translate to APPLY,
            // which SQLite does not support.
            // Access filtering leaves only primaries in the base query, but a play can be recorded
            // against any version, so each row is attributed to its group's primary before the join.
            var playedByGroupPrimary = context.UserData
                .AsNoTracking()
                .Where(ud => ud.ItemId != EF.Constant(BaseItemRepository.PlaceholderId))
                .Where(ud => ud.Played)
                .Join(
                    context.BaseItems.AsNoTracking(),
                    ud => ud.ItemId,
                    bi => bi.Id,
                    (ud, bi) => new { ud.UserId, ItemId = bi.PrimaryVersionId ?? bi.Id, ud.LastPlayedDate });

            var playedWithDates = lastWatchedByDateBase
                .Join(
                    playedByGroupPrimary,
                    e => new { UserId = userId, ItemId = e.Id },
                    ud => new { ud.UserId, ud.ItemId },
                    (e, ud) => new { EpisodeId = e.Id, e.SeriesPresentationUniqueKey, ud.LastPlayedDate })
                .ToList();

            lastWatchedByDateInfo = playedWithDates
                .OrderByDescending(x => x.LastPlayedDate)
                .DistinctBy(x => x.SeriesPresentationUniqueKey)
                .ToDictionary(x => x.SeriesPresentationUniqueKey!, x => x.EpisodeId);
        }

        var allLastWatchedIds = lastWatchedInfo.Values
            .Concat(lastWatchedByDateInfo.Values)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToList();
        var lwQuery = context.BaseItems.AsNoTracking().Where(e => allLastWatchedIds.Contains(e.Id));
        lwQuery = _queryHelpers.ApplyNavigations(lwQuery, filter);
        var lastWatchedEpisodes = lwQuery.ToDictionary(e => e.Id);

        Dictionary<string, List<BaseItemEntity>> specialsBySeriesKey = new();
        if (includeSpecials)
        {
            var specialsQuery = context.BaseItems
                .AsNoTracking()
                .Where(e => e.Type == episodeTypeName)
                .Where(e => e.SeriesPresentationUniqueKey != null && seriesKeys.Contains(e.SeriesPresentationUniqueKey))
                .Where(e => e.ParentIndexNumber == 0)
                .Where(e => !e.IsVirtualItem);
            specialsQuery = _queryHelpers.ApplyAccessFiltering(context, specialsQuery, filter);
            specialsQuery = _queryHelpers.ApplyNavigations(specialsQuery, filter).AsSingleQuery();

            foreach (var special in specialsQuery)
            {
                var key = special.SeriesPresentationUniqueKey!;
                if (!specialsBySeriesKey.TryGetValue(key, out var list))
                {
                    list = new List<BaseItemEntity>();
                    specialsBySeriesKey[key] = list;
                }

                list.Add(special);
            }
        }

        var positionLookup = new Dictionary<string, (int Season, int Episode)>();
        foreach (var kvp in lastWatchedInfo)
        {
            if (kvp.Value != Guid.Empty
                && lastWatchedEpisodes.TryGetValue(kvp.Value, out var lw)
                && lw.ParentIndexNumber.HasValue
                && lw.IndexNumber.HasValue)
            {
                positionLookup[kvp.Key] = (lw.ParentIndexNumber.Value, lw.IndexNumber.Value);
            }
        }

        var detached = seriesKeys is SeriesKeys keys && keys.UserId == userId ? keys.Detached : null;
        if (detached is not null)
        {
            foreach (var (key, position) in detached)
            {
                var previous = positionLookup.GetValueOrDefault(key);
                if ((position.Season, position.Episode).CompareTo(previous) > 0)
                {
                    positionLookup[key] = (position.Season, position.Episode);
                    lastWatchedInfo.Remove(key);
                }
            }
        }

        var allUnplayedBase = context.BaseItems
            .AsNoTracking()
            .Where(e => e.Type == episodeTypeName)
            .Where(e => e.SeriesPresentationUniqueKey != null && seriesKeys.Contains(e.SeriesPresentationUniqueKey))
            .Where(e => e.ParentIndexNumber != 0)
            .Where(e => !e.IsVirtualItem)
            .Where(DescendantQueryHelper.IsUnplayedBy(userId));
        allUnplayedBase = _queryHelpers.ApplyAccessFiltering(context, allUnplayedBase, filter);
        var allUnplayedCandidates = allUnplayedBase
            .Select(e => new
            {
                e.Id,
                e.SeriesPresentationUniqueKey,
                e.ParentIndexNumber,
                EpisodeNumber = e.IndexNumber
            })
            .ToList();

        var nextEpisodeIds = new HashSet<Guid>();
        var seriesNextIdMap = new Dictionary<string, Guid>();

        foreach (var seriesKey in seriesKeys)
        {
            var candidates = allUnplayedCandidates
                .Where(c => c.SeriesPresentationUniqueKey == seriesKey);

            if (positionLookup.TryGetValue(seriesKey, out var pos))
            {
                candidates = candidates.Where(c =>
                    c.ParentIndexNumber > pos.Season
                    || (c.ParentIndexNumber == pos.Season && c.EpisodeNumber > pos.Episode));
            }

            var nextCandidate = candidates
                .OrderBy(c => c.ParentIndexNumber)
                .ThenBy(c => c.EpisodeNumber)
                .FirstOrDefault();

            if (nextCandidate is not null && nextCandidate.Id != Guid.Empty)
            {
                nextEpisodeIds.Add(nextCandidate.Id);
                seriesNextIdMap[seriesKey] = nextCandidate.Id;
            }
        }

        var seriesNextPlayedIdMap = new Dictionary<string, Guid>();
        if (includeWatchedForRewatching)
        {
            var allPlayedBase = context.BaseItems
                .AsNoTracking()
                .Where(e => e.Type == episodeTypeName)
                .Where(e => e.SeriesPresentationUniqueKey != null && seriesKeys.Contains(e.SeriesPresentationUniqueKey))
                .Where(e => e.ParentIndexNumber != 0)
                .Where(e => !e.IsVirtualItem)
                .Where(DescendantQueryHelper.IsPlayedBy(userId));
            allPlayedBase = _queryHelpers.ApplyAccessFiltering(context, allPlayedBase, filter);
            var allPlayedCandidates = allPlayedBase
                .Select(e => new
                {
                    e.Id,
                    e.SeriesPresentationUniqueKey,
                    e.ParentIndexNumber,
                    EpisodeNumber = e.IndexNumber
                })
                .ToList();

            foreach (var seriesKey in seriesKeys)
            {
                if (!lastWatchedByDateInfo.TryGetValue(seriesKey, out var lastByDateId))
                {
                    continue;
                }

                var lastByDateEntity = lastWatchedEpisodes.GetValueOrDefault(lastByDateId);
                if (lastByDateEntity is null)
                {
                    continue;
                }

                var playedCandidates = allPlayedCandidates
                    .Where(c => c.SeriesPresentationUniqueKey == seriesKey);

                if (lastByDateEntity.ParentIndexNumber.HasValue && lastByDateEntity.IndexNumber.HasValue)
                {
                    var lastSeason = lastByDateEntity.ParentIndexNumber.Value;
                    var lastEp = lastByDateEntity.IndexNumber.Value;
                    playedCandidates = playedCandidates.Where(c =>
                        c.ParentIndexNumber > lastSeason
                        || (c.ParentIndexNumber == lastSeason && c.EpisodeNumber > lastEp));
                }

                var nextPlayedCandidate = playedCandidates
                    .OrderBy(c => c.ParentIndexNumber)
                    .ThenBy(c => c.EpisodeNumber)
                    .FirstOrDefault();

                if (nextPlayedCandidate is not null && nextPlayedCandidate.Id != Guid.Empty)
                {
                    nextEpisodeIds.Add(nextPlayedCandidate.Id);
                    seriesNextPlayedIdMap[seriesKey] = nextPlayedCandidate.Id;
                }
            }
        }

        var nextEpisodes = new Dictionary<Guid, BaseItemEntity>();
        if (nextEpisodeIds.Count > 0)
        {
            var nextQuery = context.BaseItems.AsNoTracking().Where(e => nextEpisodeIds.Contains(e.Id));
            nextQuery = _queryHelpers.ApplyNavigations(nextQuery, filter).AsSingleQuery();
            nextEpisodes = nextQuery.ToDictionary(e => e.Id);
        }

        var result = new Dictionary<string, NextUpEpisodeBatchResult>();
        foreach (var seriesKey in seriesKeys)
        {
            var batchResult = new NextUpEpisodeBatchResult();

            if (lastWatchedInfo.TryGetValue(seriesKey, out var lwId) && lwId != Guid.Empty)
            {
                if (lastWatchedEpisodes.TryGetValue(lwId, out var entity))
                {
                    batchResult.LastWatched = _queryHelpers.DeserializeBaseItem(entity, filter.SkipDeserialization);
                }
            }

            if (batchResult.LastWatched is null && detached is not null && detached.TryGetValue(seriesKey, out var position))
            {
                batchResult.DetachedPosition = position;
            }

            if (seriesNextIdMap.TryGetValue(seriesKey, out var nextId) && nextEpisodes.TryGetValue(nextId, out var nextEntity))
            {
                batchResult.NextUp = _queryHelpers.DeserializeBaseItem(nextEntity, filter.SkipDeserialization);
            }

            if (includeSpecials && specialsBySeriesKey.TryGetValue(seriesKey, out var specials))
            {
                batchResult.Specials = specials.Select(s => _queryHelpers.DeserializeBaseItem(s, filter.SkipDeserialization)!).ToList();
            }
            else
            {
                batchResult.Specials = Array.Empty<BaseItemDto>();
            }

            if (includeWatchedForRewatching)
            {
                if (lastWatchedByDateInfo.TryGetValue(seriesKey, out var lastByDateId) &&
                    lastWatchedEpisodes.TryGetValue(lastByDateId, out var lastByDateEntity))
                {
                    batchResult.LastWatchedForRewatching = _queryHelpers.DeserializeBaseItem(lastByDateEntity, filter.SkipDeserialization);
                }

                if (seriesNextPlayedIdMap.TryGetValue(seriesKey, out var nextPlayedId) &&
                    nextEpisodes.TryGetValue(nextPlayedId, out var nextPlayedEntity))
                {
                    batchResult.NextPlayedForRewatching = _queryHelpers.DeserializeBaseItem(nextPlayedEntity, filter.SkipDeserialization);
                }
            }

            result[seriesKey] = batchResult;
        }

        return result;
    }

    // Carry the positions through the two stages of a home query without a second history lookup.
    private sealed class SeriesKeys(string[] keys, Guid userId, IReadOnlyDictionary<string, (int Season, int Episode, DateTime Date)> detached)
        : ReadOnlyCollection<string>(keys)
    {
        public Guid UserId { get; } = userId;

        public IReadOnlyDictionary<string, (int Season, int Episode, DateTime Date)> Detached { get; } = detached;
    }
}
