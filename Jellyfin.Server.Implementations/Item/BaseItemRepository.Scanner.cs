#pragma warning disable RS0030 // Do not use banned APIs

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Extensions;
using Jellyfin.Extensions.Json;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.EntityFrameworkCore;
using BaseItemDto = MediaBrowser.Controller.Entities.BaseItem;
using DbLinkedChildType = Jellyfin.Database.Implementations.Entities.LinkedChildType;

namespace Jellyfin.Server.Implementations.Item;

/// <content>
/// What the library scanner reads and writes in bulk.
/// </content>
public sealed partial class BaseItemRepository
{
    /// <inheritdoc />
    public async IAsyncEnumerable<KnownFile> GetKnownFilesAsync(Guid libraryId, FolderScope? scope, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var context = await _dbProvider.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            // A playlist, and a box set without media in its folder, are folders to the server and still found as files.
            var playlistType = typeof(Playlist).FullName;
            var boxSetType = typeof(BoxSet).FullName;
            var items = GetItemsOfLibrary(context, libraryId, scope)
                .Where(e => e.Path != null && !e.IsVirtualItem)
                .Where(e => !e.IsFolder || e.Type == playlistType || (e.Type == boxSetType && !context.BaseItems.Any(c => c.ParentId == e.Id)));

            // The streams that the probe takes from other files: subtitles and audio tracks of videos, and lyrics of audio. The latter are
            // not marked as external.
            var externalFiles = await items
                .Join(
                    context.MediaStreamInfos
                        .AsNoTracking()
                        .Where(s => s.Path != null
                            && ((s.IsExternal && (s.StreamType == MediaStreamTypeEntity.Subtitle || s.StreamType == MediaStreamTypeEntity.Audio)) || s.StreamType == MediaStreamTypeEntity.Lyric)),
                    e => e.Id,
                    s => s.ItemId,
                    (e, s) => new { s.ItemId, s.Path })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            var externalFilesByItem = externalFiles.ToLookup(s => s.ItemId, s => _appHost.ExpandVirtualPath(s.Path!));

            var imagesByItem = await GetImagePathsAsync(context, items, cancellationToken).ConfigureAwait(false);

            var rows = items
                .Select(e => new { e.Id, e.Path, e.Size, e.DateModified, e.DateLastSaved, e.DateLastRefreshed, IsPart = e.OwnerId != null && e.ExtraType == null })
                .AsAsyncEnumerable();
            await foreach (var row in rows.WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                yield return new KnownFile(
                    row.Id,
                    _appHost.ExpandVirtualPath(row.Path!),
                    row.Size,
                    row.DateModified ?? DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc),
                    externalFilesByItem[row.Id].ToList())
                {
                    DateLastSavedUtc = row.DateLastSaved ?? default,
                    DateLastRefreshedUtc = row.DateLastRefreshed,
                    ImagePaths = imagesByItem[row.Id].ToList(),
                    IsPartOfOtherItem = row.IsPart
                };
            }
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<KnownFolder>> GetKnownFoldersAsync(Guid libraryId, FolderScope? scope, CancellationToken cancellationToken)
    {
        var context = await _dbProvider.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            var playlistType = typeof(Playlist).FullName;
            var items = GetItemsOfLibrary(context, libraryId, scope).Where(e => e.IsFolder && !e.IsVirtualItem && e.Type != playlistType);
            var imagesByItem = await GetImagePathsAsync(context, items, cancellationToken).ConfigureAwait(false);
            var rows = await items
                .Select(e => new { e.Id, e.Path, e.DateLastSaved, e.DateLastRefreshed })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            return rows
                .Select(r => new KnownFolder(r.Id, string.IsNullOrEmpty(r.Path) ? null : _appHost.ExpandVirtualPath(r.Path))
                {
                    DateLastSavedUtc = r.DateLastSaved ?? default,
                    DateLastRefreshedUtc = r.DateLastRefreshed,
                    ImagePaths = imagesByItem[r.Id].ToList()
                })
                .ToList();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Guid>> GetNeverRefreshedNamesAsync(IReadOnlyCollection<BaseItemKind> types, CancellationToken cancellationToken)
    {
        var typeNames = types.Select(t => _itemTypeLookup.BaseItemKindNames[t]).ToList();
        var context = await _dbProvider.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            // An artist with a parent has a folder in a library.
            return await context.BaseItems
                .AsNoTracking()
                .Where(e => typeNames.Contains(e.Type) && e.DateLastRefreshed == null && e.ParentId == null)
                .OrderBy(e => e.Name)
                .Select(e => e.Id)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<KnownItem> GetKnownFolderItems(Guid libraryId)
    {
        using var context = _dbProvider.CreateDbContext();
        var folders = context.BaseItems.AsNoTracking().Where(e => e.IsFolder);
        var providerIds = context.BaseItemProviders
            .AsNoTracking()
            .Where(p => folders.Any(e => e.Id == p.ItemId))
            .Select(p => new { p.ItemId, p.ProviderId, p.ProviderValue })
            .AsEnumerable()
            .ToLookup(p => p.ItemId, p => KeyValuePair.Create(p.ProviderId, p.ProviderValue));
        return GetKnownItems(context, folders, libraryId, providerIds);
    }

    /// <inheritdoc />
    public IReadOnlyList<KnownItem> GetKnownFileItems(Guid libraryId, FolderScope? scope)
    {
        using var context = _dbProvider.CreateDbContext();
        return GetKnownItems(context, GetItemsOfLibrary(context, libraryId, scope).Where(e => !e.IsFolder), libraryId);
    }

    /// <inheritdoc />
    public IReadOnlyList<KnownItem> GetKnownOwnedItems(IReadOnlyCollection<Guid> ownerIds)
    {
        ArgumentNullException.ThrowIfNull(ownerIds);
        if (ownerIds.Count == 0)
        {
            return [];
        }

        using var context = _dbProvider.CreateDbContext();
        Guid?[] ids = ownerIds.Distinct().Select(id => (Guid?)id).ToArray();
        return GetKnownItems(context, context.BaseItems.AsNoTracking().WhereOneOrMany(ids, e => e.OwnerId));
    }

    /// <inheritdoc />
    public IReadOnlyList<KnownItem> GetKnownChildren(IReadOnlyList<Guid> folderIds)
    {
        ArgumentNullException.ThrowIfNull(folderIds);
        if (folderIds.Count == 0)
        {
            return [];
        }

        // Two simple queries, each of which has its own index.
        using var context = _dbProvider.CreateDbContext();
        Guid?[] ids = folderIds.Distinct().Select(id => (Guid?)id).ToArray();
        return GetKnownItems(context, context.BaseItems.AsNoTracking().WhereOneOrMany(ids, e => e.ParentId))
            .Concat(GetKnownItems(context, context.BaseItems.AsNoTracking().WhereOneOrMany(ids, e => e.SeasonId)))
            .DistinctBy(i => i.ItemId)
            .ToList();
    }

    /// <inheritdoc />
    public IReadOnlyList<BaseItemDto> GetItemsByPath(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (paths.Count == 0)
        {
            return [];
        }

        var storedPaths = paths.Select(p => GetPathToSave(p)!).Distinct().ToList();
        using var context = _dbProvider.CreateDbContext();
        return ApplyNavigations(context.BaseItems.AsNoTracking().WhereOneOrMany(storedPaths, e => e.Path), new InternalItemsQuery { DtoOptions = new DtoOptions(true) })
            .Include(e => e.TrailerTypes)
            .AsSplitQuery()
            .AsEnumerable()
            .Select(e => DeserializeBaseItem(e))
            .OfType<BaseItemDto>()
            .ToList();
    }

    /// <inheritdoc />
    public IReadOnlyList<BaseItemDto> GetEmptyFolders(Guid libraryId)
    {
        string[] linkedTypes = [typeof(Playlist).FullName!, typeof(BoxSet).FullName!];
        using var context = _dbProvider.CreateDbContext();
        var folders = GetItemsOfLibrary(context, libraryId, null)
            .Where(e => e.IsFolder && !e.IsVirtualItem && !linkedTypes.Contains(e.Type))
            .Where(e => !context.BaseItems.Any(c => c.ParentId == e.Id && !c.IsVirtualItem))

            // The episodes of a season without a folder are in the folder of the series.
            .Where(e => !context.BaseItems.Any(c => c.SeasonId == e.Id && !c.IsVirtualItem));
        return ApplyNavigations(folders, new InternalItemsQuery { DtoOptions = new DtoOptions(true) })
            .AsSplitQuery()
            .AsEnumerable()
            .Select(e => DeserializeBaseItem(e))
            .OfType<BaseItemDto>()
            .ToList();
    }

    /// <inheritdoc />
    public IReadOnlyList<string> GetUsedNames(BaseItemKind kind, IReadOnlyCollection<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        if (names.Count == 0)
        {
            return [];
        }

        using var context = _dbProvider.CreateDbContext();
        if (kind == BaseItemKind.Person)
        {
            // There is no clean name for people. The database only knows the lower case of ASCII letters, so the exact name comes first.
            var exactNames = names.Select(n => n.Trim()).Distinct().ToList();
            var lowerNames = exactNames.Select(n => n.ToLowerInvariant()).Distinct().ToList();
            var credited = context.Peoples.AsNoTracking().Where(p => p.BaseItems!.Any());
            return credited.WhereOneOrMany(exactNames, p => p.Name.Trim())
                .Select(p => p.Name)
#pragma warning disable CA1304, CA1311 // The database does that.
                .Union(credited.WhereOneOrMany(lowerNames, p => p.Name.Trim().ToLower()).Select(p => p.Name))
#pragma warning restore CA1304, CA1311
                .ToList();
        }

        var valueTypes = kind switch
        {
            BaseItemKind.Genre or BaseItemKind.MusicGenre => _getGenreValueTypes,
            BaseItemKind.Studio => _getStudiosValueTypes,
            BaseItemKind.MusicArtist => _getAllArtistsValueTypes,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Items do not refer to it by its name.")
        };
        var maps = context.ItemValuesMap.AsNoTracking();
        var musicTypes = _itemTypeLookup.MusicGenreTypes;
        maps = kind switch
        {
            BaseItemKind.Genre => maps.Where(m => !musicTypes.Contains(m.Item.Type)),
            BaseItemKind.MusicGenre => maps.Where(m => musicTypes.Contains(m.Item.Type)),
            _ => maps
        };
        var cleanNames = names.Select(n => n.GetCleanValue()).Distinct().ToList();
        return context.ItemValues
            .AsNoTracking()
            .WhereOneOrMany(valueTypes, v => v.Type)
            .WhereOneOrMany(cleanNames, v => v.CleanValue)
            .Where(v => maps.Any(m => m.ItemValueId == v.ItemValueId))
            .Select(v => v.Value)
            .Distinct()
            .ToList();
    }

    /// <inheritdoc />
    public IReadOnlyList<Guid> GetMoviesOfCollection(string collectionName, IReadOnlyList<Guid> folderIds)
    {
        ArgumentException.ThrowIfNullOrEmpty(collectionName);
        ArgumentNullException.ThrowIfNull(folderIds);

        // The name is only in the serialized data, written in exactly this way.
        var data = $"\"{nameof(Movie.TmdbCollectionName)}\":{JsonSerializer.Serialize(collectionName, JsonDefaults.Options)}";
        var movieType = typeof(Movie).FullName;
        using var context = _dbProvider.CreateDbContext();
        return context.BaseItems
            .AsNoTracking()
            .Where(e => e.Type == movieType && !e.IsVirtualItem && e.OwnerId == null && e.PrimaryVersionId == null)
            .Where(e => e.Data!.Contains(data))
            .Where(e => context.AncestorIds.Any(a => a.ItemId == e.Id && folderIds.Contains(a.ParentItemId)))
            .Select(e => e.Id)
            .ToList();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Guid>> ApplyPersistencePlanAsync(PersistencePlan plan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var deletes = plan.Operations.Where(o => o.Kind == PersistenceOperationKind.Delete).ToList();
        var saves = plan.Operations
            .Where(o => o.Kind != PersistenceOperationKind.Delete && !o.ItemId.Equals(PlaceholderId))
            .GroupBy(o => o.ItemId)
            .Select(g => g.Last())
            .ToList();
        if (saves.Find(o => o.Item is null || !o.Item.Id.Equals(o.ItemId)) is { } invalid)
        {
            throw new ArgumentException($"The operation for {invalid.ItemId} does not have that item.", nameof(plan));
        }

        if (deletes.Exists(o => o.ItemId.Equals(Guid.Empty) || o.ItemId.Equals(PlaceholderId)))
        {
            throw new ArgumentException("An empty ID and the placeholder cannot be deleted.", nameof(plan));
        }

        IReadOnlyList<Guid> reroutedIds = [];
        var context = await _dbProvider.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                if (saves.Count > 0)
                {
                    SaveItems(context, saves);
                    context.ChangeTracker.Clear();
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var replacements = saves.Concat(deletes)
                    .Where(o => o.ReplacementId is { } id && !id.Equals(o.ItemId))
                    .DistinctBy(o => o.ItemId)
                    .ToDictionary(o => o.ItemId, o => o.ReplacementId!.Value);
                if (replacements.Count > 0)
                {
                    reroutedIds = RerouteLinks(context, replacements);
                    UserDataWriter.Copy(context, replacements, saves.ToDictionary(o => o.ItemId, o => o.UserDataKeys));
                    context.ChangeTracker.Clear();
                }

                // After the items, because what is kept can have been moved out of what is deleted.
                if (deletes.Count > 0)
                {
                    ItemDeleter.Delete(context, deletes.Select(o => o.ItemId).Distinct().ToList());
                    context.ChangeTracker.Clear();
                    cancellationToken.ThrowIfCancellationRequested();
                }

                // Last, because it can come from what was deleted. What is neither new nor an heir keeps what it has.
                var userData = UserDataWriter.Save(
                    context,
                    saves.Where(o => o.Kind == PersistenceOperationKind.Insert || o.Source is { IsFirstRefresh: true }).Select(o => (o.ItemId, Keys: o.UserDataKeys))
                        .Concat(plan.UserDataHeirs)
                        .Concat(saves.Select(o => (o.ItemId, Keys: (IReadOnlyList<string>)[])))
                        .DistinctBy(i => i.ItemId)
                        .ToList());

                // What is saved has a newer date.
                var checkedIds = plan.CheckedItems.Except(plan.Operations.Select(o => o.ItemId)).ToList();
                if (checkedIds.Count > 0)
                {
                    await UpdateDateLastSavedAsync(context, checkedIds, plan.CheckedUtc, cancellationToken).ConfigureAwait(false);
                }

                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

                foreach (var operation in saves)
                {
                    operation.Item!.UserData = userData[operation.ItemId].ToArray();
                }
            }
        }

        return reroutedIds;
    }

    /// <inheritdoc />
    public async Task UpdateDateLastSavedAsync(IReadOnlyList<Guid> itemIds, DateTime dateLastSaved, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(itemIds);

        var context = await _dbProvider.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            await UpdateDateLastSavedAsync(context, itemIds, dateLastSaved, cancellationToken).ConfigureAwait(false);
        }
    }

    private static Task UpdateDateLastSavedAsync(JellyfinDbContext context, IReadOnlyList<Guid> itemIds, DateTime dateLastSaved, CancellationToken cancellationToken)
        => context.BaseItems
            .WhereOneOrMany(itemIds, e => e.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.DateLastSaved, dateLastSaved), cancellationToken);

    private List<KnownItem> GetKnownItems(
        JellyfinDbContext context,
        IQueryable<BaseItemEntity> items,
        Guid? libraryId = null,
        ILookup<Guid, KeyValuePair<string, string>>? providerIds = null)
        => items
            .Select(e => new
            {
                e.Id,
                e.Type,
                e.Path,
                e.ParentId,
                e.OwnerId,
                e.PrimaryVersionId,
                e.SeasonId,
                e.IsVirtualItem,
                e.IsFolder,
                e.IsInMixedFolder,
                e.DateCreated,
                e.DateLastRefreshed,
                e.IsLocked,
                e.IndexNumber,
                CleanName = e.IsFolder ? e.CleanName : null,
                IsInLibrary = libraryId != null && context.AncestorIds.Any(a => a.ItemId == e.Id && a.ParentItemId == libraryId)
            })
            .AsEnumerable()
            .Select(e => new KnownItem(e.Id, e.Type, string.IsNullOrEmpty(e.Path) ? null : _appHost.ExpandVirtualPath(e.Path), e.ParentId ?? Guid.Empty)
            {
                OwnerId = e.OwnerId ?? Guid.Empty,
                IsVersion = e.PrimaryVersionId is not null,
                SeasonId = e.SeasonId ?? Guid.Empty,
                IsVirtualItem = e.IsVirtualItem,
                IsFolder = e.IsFolder,
                IsInMixedFolder = e.IsInMixedFolder,
                IsInLibrary = e.IsInLibrary,
                DateCreated = e.DateCreated,
                DateLastRefreshedUtc = e.DateLastRefreshed,
                IsLocked = e.IsLocked,
                IndexNumber = e.IndexNumber,
                CleanName = e.CleanName,
                ProviderIds = providerIds is not null && providerIds.Contains(e.Id) ? providerIds[e.Id].ToList() : []
            })
            .ToList();

    /// <summary>
    /// Limits items to a folder. This is only as exact as the database can do it quickly: nothing in the folder is missing, but items from
    /// elsewhere can be left.
    /// </summary>
    /// <param name="items">The items.</param>
    /// <param name="path">The path of the folder, as it is stored.</param>
    /// <param name="includesSubfolders">Whether what is in the subfolders is included as well.</param>
    /// <param name="ignoresCase">Whether paths are the same that only differ in upper and lower case.</param>
    /// <param name="hasDataFolders">Whether a data folder of the server is in the folder. These are stored as placeholders that start with a
    /// percent sign, so nothing in them starts with the path. People and studios are in there as well, and there can be many of them.</param>
    /// <returns>Those that can be in the folder.</returns>
    internal static IQueryable<BaseItemEntity> LimitToFolder(IQueryable<BaseItemEntity> items, string path, bool includesSubfolders, bool ignoresCase, bool hasDataFolders)
    {
        // The database only knows the lower case of ASCII letters.
        if (ignoresCase && !Ascii.IsValid(path))
        {
            return items;
        }

        var folder = Path.TrimEndingDirectorySeparator(path);
        var start = Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
        var separator = Path.DirectorySeparatorChar.ToString();

#pragma warning disable CA1304, CA1309, CA1310, CA1311, CA1862, CA1866 // The database compares them.
        if (ignoresCase)
        {
            folder = folder.ToLowerInvariant();
            start = start.ToLowerInvariant();
            items = items.Where(e => e.Path!.ToLower() == folder || e.Path.ToLower().StartsWith(start) || (hasDataFolders && e.Path.StartsWith("%")));
        }
        else
        {
            // Unlike StartsWith, this uses the index.
            var end = start[..^1] + (char)(start[^1] + 1);
            items = hasDataFolders
                ? items.Where(e => e.Path == folder
                    || (string.Compare(e.Path, start) >= 0 && string.Compare(e.Path, end) < 0)
                    || (string.Compare(e.Path, "%") >= 0 && string.Compare(e.Path, "&") < 0))
                : items.Where(e => e.Path == folder || (string.Compare(e.Path, start) >= 0 && string.Compare(e.Path, end) < 0));
        }

        return includesSubfolders
            ? items
            : items.Where(e => e.Path!.Length <= start.Length || !e.Path.Substring(start.Length).Contains(separator) || (hasDataFolders && e.Path.StartsWith("%")));
#pragma warning restore CA1304, CA1309, CA1310, CA1311, CA1862, CA1866
    }

    // The database does not know which way is shorter: starting from the library would read all of it for a single folder, and starting from
    // the items would read those of all libraries for a whole one. On Windows, the case of a path makes no difference, and the index does not
    // help with that. Starting from the items would read all of the server there, with all people.
    private IQueryable<BaseItemEntity> GetItemsOfLibrary(JellyfinDbContext context, Guid libraryId, FolderScope? scope)
    {
        var items = context.BaseItems.AsNoTracking();
        var itemsOfLibrary = context.AncestorIds.AsNoTracking().Where(a => a.ParentItemId == libraryId).Join(items, a => a.ItemId, e => e.Id, (_, e) => e);
        if (scope is null)
        {
            return itemsOfLibrary;
        }

        var ignoresCase = OperatingSystem.IsWindows();
        var itemsOfFolder = LimitToFolder(ignoresCase ? itemsOfLibrary : items, GetPathToSave(scope.Path)!, scope.IncludesSubfolders, ignoresCase, HasDataFolders(scope.Path));
        return ignoresCase ? itemsOfFolder : itemsOfFolder.Where(e => context.AncestorIds.Any(a => a.ItemId == e.Id && a.ParentItemId == libraryId));
    }

    private bool HasDataFolders(string path)
    {
        var start = AddSeparator(path);
        var paths = _serverConfigurationManager.ApplicationPaths;
        return IsInside(paths.DataPath) || IsInside(paths.InternalMetadataPath);

        // The placeholders are put in without looking at the case. A folder that is not known could be anywhere.
        bool IsInside(string? dataPath) => string.IsNullOrEmpty(dataPath) || AddSeparator(dataPath).StartsWith(start, StringComparison.OrdinalIgnoreCase);

        static string AddSeparator(string folder) => Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
    }

    private async Task<ILookup<Guid, string>> GetImagePathsAsync(JellyfinDbContext context, IQueryable<BaseItemEntity> items, CancellationToken cancellationToken)
    {
        var images = await items
            .Join(context.BaseItemImageInfos.AsNoTracking(), e => e.Id, i => i.ItemId, (e, i) => new { i.ItemId, i.Path })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return images
            .Select(i => (i.ItemId, Path: _appHost.ExpandVirtualPath(i.Path)))
            .Where(i => !i.Path.Contains("://", StringComparison.Ordinal))
            .ToLookup(i => i.ItemId, i => i.Path);
    }

    // The probe does not know the images of the chapters. As long as the file is the same, they still show what they are for.
    private static Dictionary<(Guid ItemId, long StartPositionTicks), (string? Path, DateTime? DateModified)> GetChapterImages(
        JellyfinDbContext context,
        IReadOnlyList<PersistenceOperation> operations)
    {
        var ids = operations
            .Where(o => o is { Kind: not PersistenceOperationKind.Insert, Source: { WasProbed: true, WasFileModified: false } })
            .Select(o => o.ItemId)
            .ToArray();
        return ids.Length == 0
            ? []
            : context.Chapters
                .AsNoTracking()
                .WhereOneOrMany(ids, e => e.ItemId)
                .Where(e => e.ImagePath != null)
                .Select(e => new { e.ItemId, e.StartPositionTicks, e.ImagePath, e.ImageDateModified })
                .AsEnumerable()
                .DistinctBy(e => (e.ItemId, e.StartPositionTicks))
                .ToDictionary(e => (e.ItemId, e.StartPositionTicks), e => (e.ImagePath, e.ImageDateModified));
    }

    private void SaveItems(JellyfinDbContext context, IReadOnlyList<PersistenceOperation> operations)
    {
        // The plan says what happens to versions that a video no longer has.
        var writer = new ItemWriter(context, _appHost, _logger);
        writer.Save(PlanAncestry.GetRows(context, operations));
        context.ChangeTracker.Clear();

        // What is in these folders can come in a later transaction, or did not change at all.
        AncestorWriter.UpdateContents(context, writer.MovedFolderIds);

        // The stored streams of a file that was not probed are still right.
        var probed = operations.Where(o => o.Source is { WasProbed: true }).Select(o => (o.ItemId, Source: o.Source!)).ToList();
        if (probed.Count > 0)
        {
            var ids = probed.Select(p => p.ItemId).ToArray();
            var chapterImages = GetChapterImages(context, operations);
            context.MediaStreamInfos.WhereOneOrMany(ids, e => e.ItemId).ExecuteDelete();
            context.Chapters.WhereOneOrMany(ids, e => e.ItemId).ExecuteDelete();
            context.AttachmentStreamInfos.WhereOneOrMany(ids, e => e.ItemId).ExecuteDelete();
            foreach (var (id, source) in probed)
            {
                context.MediaStreamInfos.AddRange(source.MediaStreams.Select(s => MediaStreamRepository.Map(s, id, _appHost)));
                context.Chapters.AddRange(source.Chapters.Select((c, i) =>
                {
                    var chapter = ChapterRepository.Map(c, i, id);
                    if (chapterImages.TryGetValue((id, c.StartPositionTicks), out var image))
                    {
                        (chapter.ImagePath, chapter.ImageDateModified) = image;
                    }

                    return chapter;
                }));
                context.AttachmentStreamInfos.AddRange(source.Attachments.Select(a => MediaAttachmentRepository.Map(a, id)));
            }

            context.SaveChanges();
            context.ChangeTracker.Clear();
        }

        var people = operations.Where(o => o.Source is not null && o.Item!.SupportsPeople).ToDictionary(o => o.ItemId, o => o.Source!.People);
        if (people.Count > 0)
        {
            PeopleWriter.Save(context, people);
        }
    }

    private static List<Guid> RerouteLinks(JellyfinDbContext context, Dictionary<Guid, Guid> replacements)
    {
        var links = context.LinkedChildren
            .Where(e => e.ChildType == DbLinkedChildType.Manual)
            .WhereOneOrMany(replacements.Keys.ToList(), e => e.ChildId)
            .ToList();
        if (links.Count == 0)
        {
            return [];
        }

        var parentIds = links.Select(l => l.ParentId).Distinct().ToList();
        var playlistType = typeof(Playlist).FullName;
        var playlistIds = context.BaseItems
            .WhereOneOrMany(parentIds, e => e.Id)
            .Where(e => e.Type == playlistType)
            .Select(e => e.Id)
            .ToHashSet();
        var targetIds = replacements.Values.Distinct().ToList();
        var present = context.LinkedChildren
            .Where(e => e.ChildType == DbLinkedChildType.Manual)
            .WhereOneOrMany(targetIds, e => e.ChildId)
            .Select(e => new { e.ParentId, e.ChildId })
            .AsEnumerable()
            .Select(e => (e.ParentId, e.ChildId))
            .ToHashSet();

        // As when they are saved, a playlist can have the same item several times, and anything else only once.
        foreach (var link in links)
        {
            if (playlistIds.Contains(link.ParentId) || present.Add((link.ParentId, replacements[link.ChildId])))
            {
                link.ChildId = replacements[link.ChildId];
            }
            else
            {
                context.LinkedChildren.Remove(link);
            }
        }

        context.SaveChanges();
        return parentIds;
    }
}
