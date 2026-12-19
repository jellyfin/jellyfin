using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Server.ServerSetupApp;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Server.Migrations.Routines;

/// <summary>
/// Fixes incorrect OwnerId relationships where video/movie items are children of other video/movie items.
/// These are alternate versions (4K vs 1080p) that were incorrectly linked as parent-child relationships
/// by the auto-merge logic. Only legitimate extras (trailers, behind-the-scenes) should have OwnerId set.
/// Also removes duplicate database entries for the same file path.
/// </summary>
[JellyfinMigration("2026-01-15T12:00:00", nameof(FixIncorrectOwnerIdRelationships))]
[JellyfinMigrationBackup(JellyfinDb = true)]
public class FixIncorrectOwnerIdRelationships : IAsyncMigrationRoutine
{
    private const string AggregateFolderType = "MediaBrowser.Controller.Entities.AggregateFolder";
    private const string UserRootFolderType = "MediaBrowser.Controller.Entities.UserRootFolder";
    private const string FolderType = "MediaBrowser.Controller.Entities.Folder";
    private const string SeriesType = "MediaBrowser.Controller.Entities.TV.Series";
    private const string VideoType = "MediaBrowser.Controller.Entities.Video";
    private const string MovieType = "MediaBrowser.Controller.Entities.Movies.Movie";
    private const string EpisodeType = "MediaBrowser.Controller.Entities.TV.Episode";
    private const string MusicVideoType = "MediaBrowser.Controller.Entities.MusicVideo";
    private const string TrailerType = "MediaBrowser.Controller.Entities.Trailer";

    private static readonly string[] DuplicateCandidateTypes =
    [
        VideoType,
        MovieType,
        EpisodeType,
        MusicVideoType,
        TrailerType,
        SeriesType,
        FolderType
    ];

    private static readonly HashSet<string> ConcreteVideoTypes = new(StringComparer.Ordinal)
    {
        MovieType,
        EpisodeType,
        MusicVideoType,
        TrailerType
    };

    private readonly IStartupLogger<FixIncorrectOwnerIdRelationships> _logger;
    private readonly IDbContextFactory<JellyfinDbContext> _dbContextFactory;
    private readonly ILibraryManager _libraryManager;
    private readonly IItemPersistenceService _persistenceService;
    private readonly IServerApplicationHost _appHost;

    /// <summary>
    /// Initializes a new instance of the <see cref="FixIncorrectOwnerIdRelationships"/> class.
    /// </summary>
    /// <param name="logger">The startup logger.</param>
    /// <param name="dbContextFactory">The database context factory.</param>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="persistenceService">The item persistence service.</param>
    /// <param name="appHost">The server application host.</param>
    public FixIncorrectOwnerIdRelationships(
        IStartupLogger<FixIncorrectOwnerIdRelationships> logger,
        IDbContextFactory<JellyfinDbContext> dbContextFactory,
        ILibraryManager libraryManager,
        IItemPersistenceService persistenceService,
        IServerApplicationHost appHost)
    {
        _logger = logger;
        _dbContextFactory = dbContextFactory;
        _libraryManager = libraryManager;
        _persistenceService = persistenceService;
        _appHost = appHost;
    }

    /// <inheritdoc/>
    public async Task PerformAsync(CancellationToken cancellationToken)
    {
        var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            // Step 1: Clear incorrect OwnerId for video/movie items that are children of other video/movie items.
            // Must run before duplicate removal so deleting a duplicate cannot cascade-delete an alternate version
            // via ItemPersistenceService.DeleteItem's OwnerId closure walk.
            await ClearIncorrectOwnerIdsAsync(context, cancellationToken).ConfigureAwait(false);
            context.ChangeTracker.Clear();

            // Step 2: Find and remove duplicate database entries (same Path, different IDs)
            await RemoveDuplicateItemsAsync(context, cancellationToken).ConfigureAwait(false);

            // Step 3: Reassign orphaned extras to correct parents
            await ReassignOrphanedExtrasAsync(context, cancellationToken).ConfigureAwait(false);

            // Step 4: Populate PrimaryVersionId for alternate version children
            await PopulatePrimaryVersionIdAsync(context, cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool AreCompatibleDuplicateTypes(IReadOnlyCollection<string> distinctTypes)
    {
        if (distinctTypes.Count <= 1)
        {
            return true;
        }

        if (distinctTypes.Count != 2)
        {
            return false;
        }

        // Generic Video paired with a single concrete video subtype (e.g. Video + Movie)
        if (distinctTypes.Contains(VideoType) && distinctTypes.Any(ConcreteVideoTypes.Contains))
        {
            return true;
        }

        // Plain Folder paired with Series (stale Folder duplicate of a Series)
        return distinctTypes.Contains(FolderType) && distinctTypes.Contains(SeriesType);
    }

    private string NormalizePath(string path)
    {
        var expandedPath = _appHost.ExpandVirtualPath(path) ?? path;
        return System.IO.Path.TrimEndingDirectorySeparator(expandedPath);
    }

    private HashSet<string> GetActiveLibraryPaths()
    {
        var activeLibraryPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var virtualFolders = _libraryManager.GetVirtualFolders(false);
        if (virtualFolders is null)
        {
            return activeLibraryPaths;
        }

        foreach (var virtualFolder in virtualFolders)
        {
            if (virtualFolder.Locations is null)
            {
                continue;
            }

            foreach (var location in virtualFolder.Locations)
            {
                if (!string.IsNullOrWhiteSpace(location))
                {
                    activeLibraryPaths.Add(NormalizePath(location));
                }
            }
        }

        return activeLibraryPaths;
    }

    private async Task RemoveDuplicateItemsAsync(JellyfinDbContext context, CancellationToken cancellationToken)
    {
        // Only inspect media/folder types that this migration is meant to deduplicate,
        // excluding structural roots, UserViews, Seasons, and IItemByName metadata entities.
        var duplicatePaths = await context.BaseItems
            .Where(b => b.Path != null && b.Path != string.Empty && DuplicateCandidateTypes.Contains(b.Type))
            .GroupBy(b => b.Path)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key!)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (duplicatePaths.Count == 0)
        {
            _logger.LogInformation("No duplicate items found, skipping duplicate removal.");
            return;
        }

        _logger.LogInformation("Found {Count} paths with duplicate database entries", duplicatePaths.Count);

        var rootParentIds = (await context.BaseItems
            .Where(b => b.Type == AggregateFolderType || b.Type == UserRootFolderType)
            .Select(b => b.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false))
            .ToHashSet();

        var activeLibraryPaths = GetActiveLibraryPaths();

        // Collect all safe duplicate IDs to delete in one batch
        var allIdsToDelete = new List<Guid>();
        const int progressLogStep = 500;
        var processedPaths = 0;
        foreach (var path in duplicatePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (processedPaths > 0 && processedPaths % progressLogStep == 0)
            {
                _logger.LogInformation("Resolving duplicates: {Processed}/{Total} paths", processedPaths, duplicatePaths.Count);
            }

            processedPaths++;

            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            // Get all candidate items with this path
            var itemsWithPath = await context.BaseItems
                .Where(b => b.Path == path && DuplicateCandidateTypes.Contains(b.Type))
                .Select(b => new
                {
                    b.Id,
                    b.Type,
                    b.ParentId,
                    b.DateCreated,
                    HasDirectChildren = context.BaseItems.Any(c => c.ParentId.HasValue && c.ParentId.Value.Equals(b.Id)),
                    HasDescendants = context.AncestorIds.Any(a => a.ParentItemId.Equals(b.Id) && !a.ItemId.Equals(b.Id)),
                    HasOwnedItems = context.BaseItems.Any(c => c.OwnerId.HasValue && c.OwnerId.Value.Equals(b.Id)),
                    HasOwner = b.OwnerId.HasValue && !b.OwnerId.Value.Equals(Guid.Empty),
                    HasLinkedChildren = context.LinkedChildren.Any(lc => lc.ParentId.Equals(b.Id) || lc.ChildId.Equals(b.Id)),
                    HasPrimaryVersionReference = (b.PrimaryVersionId.HasValue && !b.PrimaryVersionId.Value.Equals(Guid.Empty))
                        || context.BaseItems.Any(c => c.PrimaryVersionId.HasValue && c.PrimaryVersionId.Value.Equals(b.Id)),
                    UserDataCount = context.UserData.Count(u => u.ItemId.Equals(b.Id))
                })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            if (itemsWithPath.Count <= 1)
            {
                continue;
            }

            var normalizedPath = NormalizePath(path);
            var containsLibraryRoot = activeLibraryPaths.Contains(normalizedPath)
                || itemsWithPath.Any(i => i.ParentId.HasValue && rootParentIds.Contains(i.ParentId.Value));
            if (containsLibraryRoot)
            {
                _logger.LogWarning(
                    "Skipping duplicate path {Path} because it includes a library root folder ({Types}).",
                    path,
                    string.Join(", ", itemsWithPath.Select(i => i.Type).Distinct()));
                continue;
            }

            var distinctTypes = itemsWithPath.Select(i => i.Type).Distinct(StringComparer.Ordinal).ToList();
            if (!AreCompatibleDuplicateTypes(distinctTypes))
            {
                _logger.LogWarning(
                    "Skipping duplicate path {Path} because it contains incompatible item types ({Types}).",
                    path,
                    string.Join(", ", distinctTypes));
                continue;
            }

            // Keep the item that has children/descendants, then owned extras, then UserData count,
            // then linked/version/owner relationships, then concrete media types
            // over generic Video/Folder, then newest, then deterministic ID.
            var itemToKeep = itemsWithPath
                .OrderByDescending(i => i.HasDirectChildren || i.HasDescendants)
                .ThenByDescending(i => i.HasOwnedItems)
                .ThenByDescending(i => i.UserDataCount)
                .ThenByDescending(i => i.HasLinkedChildren || i.HasPrimaryVersionReference || i.HasOwner)
                .ThenByDescending(i => i.Type != FolderType && i.Type != VideoType)
                .ThenByDescending(i => i.DateCreated)
                .ThenBy(i => i.Id)
                .First();

            var candidatesToDelete = itemsWithPath.Where(i => !i.Id.Equals(itemToKeep.Id)).ToList();
            if (candidatesToDelete.Any(i => i.HasDirectChildren || i.HasDescendants || i.HasOwnedItems || i.HasLinkedChildren || i.HasPrimaryVersionReference || i.HasOwner || i.UserDataCount > 0))
            {
                _logger.LogWarning(
                    "Skipping duplicate path {Path} because a candidate item still has children, descendants, extras, owner/version/linked relationships, or user data ({Types}).",
                    path,
                    string.Join(", ", distinctTypes));
                continue;
            }

            allIdsToDelete.AddRange(candidatesToDelete.Select(i => i.Id));
        }

        if (allIdsToDelete.Count > 0)
        {
            _logger.LogInformation("Deleting {Count} duplicate database entries...", allIdsToDelete.Count);

            // Delete in batches so progress is visible (item resolution and deletion can take a
            // long time on large libraries) and so we never issue one massive delete transaction.
            const int deleteBatchSize = 500;
            var deletedSoFar = 0;
            for (var offset = 0; offset < allIdsToDelete.Count; offset += deleteBatchSize)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var batchIds = allIdsToDelete.GetRange(offset, Math.Min(deleteBatchSize, allIdsToDelete.Count - offset));

                // Resolve items for metadata path cleanup, then delete this batch
                var itemsToDelete = batchIds
                    .Select(id => _libraryManager.GetItemById(id))
                    .Where(item => item is not null)
                    .ToList();
                if (itemsToDelete.Count > 0)
                {
                    _libraryManager.DeleteItemsUnsafeFast(itemsToDelete!);
                }

                // Fall back to direct DB deletion for any items that couldn't be resolved via LibraryManager
                var deletedIds = itemsToDelete.Select(i => i!.Id).ToHashSet();
                var unresolvedIds = batchIds.Where(id => !deletedIds.Contains(id)).ToList();
                if (unresolvedIds.Count > 0)
                {
                    _persistenceService.DeleteItem(unresolvedIds);
                }

                deletedSoFar += batchIds.Count;
                _logger.LogInformation("Deleting duplicates: {Deleted}/{Total} items", deletedSoFar, allIdsToDelete.Count);
            }
        }

        _logger.LogInformation("Successfully removed {Count} duplicate database entries", allIdsToDelete.Count);
    }

    private async Task ClearIncorrectOwnerIdsAsync(JellyfinDbContext context, CancellationToken cancellationToken)
    {
        // Find video/movie items with incorrect OwnerId (ExtraType is NULL or 0, pointing to another video/movie)
        var incorrectChildrenWithParent = await context.BaseItems
            .Where(b => b.OwnerId.HasValue
                && (b.ExtraType == null || b.ExtraType == 0)
                && (b.Type == "MediaBrowser.Controller.Entities.Video" || b.Type == "MediaBrowser.Controller.Entities.Movies.Movie"))
            .Where(b => context.BaseItems.Any(parent =>
                parent.Id.Equals(b.OwnerId!.Value)
                && (parent.Type == "MediaBrowser.Controller.Entities.Video" || parent.Type == "MediaBrowser.Controller.Entities.Movies.Movie")))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // Also find orphaned items (parent doesn't exist)
        var orphanedChildren = await context.BaseItems
            .Where(b => b.OwnerId.HasValue
                && (b.ExtraType == null || b.ExtraType == 0)
                && (b.Type == "MediaBrowser.Controller.Entities.Video" || b.Type == "MediaBrowser.Controller.Entities.Movies.Movie"))
            .Where(b => !context.BaseItems.Any(parent => parent.Id.Equals(b.OwnerId!.Value)))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var totalIncorrect = incorrectChildrenWithParent.Count + orphanedChildren.Count;
        if (totalIncorrect == 0)
        {
            _logger.LogInformation("No items with incorrect OwnerId found, skipping OwnerId cleanup.");
            return;
        }

        _logger.LogInformation(
            "Found {Count} video/movie items with incorrect OwnerId relationships ({WithParent} with parent, {Orphaned} orphaned)",
            totalIncorrect,
            incorrectChildrenWithParent.Count,
            orphanedChildren.Count);

        // Clear OwnerId for all incorrect items
        var allIncorrectItems = incorrectChildrenWithParent.Concat(orphanedChildren).ToList();
        foreach (var item in allIncorrectItems)
        {
            item.OwnerId = null;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Successfully cleared OwnerId for {Count} items", totalIncorrect);
    }

    private async Task ReassignOrphanedExtrasAsync(JellyfinDbContext context, CancellationToken cancellationToken)
    {
        // Find extras whose parent was deleted during duplicate removal
        var orphanedExtras = await context.BaseItems
            .Where(b => b.ExtraType != null && b.ExtraType != 0 && b.OwnerId.HasValue)
            .Where(b => !context.BaseItems.Any(parent => parent.Id.Equals(b.OwnerId!.Value)))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (orphanedExtras.Count == 0)
        {
            _logger.LogInformation("No orphaned extras found, skipping reassignment.");
            return;
        }

        _logger.LogInformation("Found {Count} orphaned extras to reassign", orphanedExtras.Count);
        const int extraProgressLogStep = 500;

        // Build a lookup of directory -> first video/movie item for parent resolution
        var extraDirectories = orphanedExtras
            .Where(e => !string.IsNullOrEmpty(e.Path))
            .Select(e => System.IO.Path.GetDirectoryName(e.Path))
            .Where(d => !string.IsNullOrEmpty(d))
            .Distinct()
            .ToList();

        // Load all potential parent video/movies with paths in one query
        var videoTypes = new[]
        {
            "MediaBrowser.Controller.Entities.Video",
            "MediaBrowser.Controller.Entities.Movies.Movie"
        };
        var potentialParents = await context.BaseItems
            .Where(b => b.Path != null && videoTypes.Contains(b.Type))
            .Select(b => new { b.Id, b.Path })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        // Build directory -> parent ID mapping
        var dirToParent = new Dictionary<string, Guid>();
        foreach (var dir in extraDirectories)
        {
            var parent = potentialParents
                .Where(p => p.Path!.StartsWith(dir!, StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p.Id)
                .FirstOrDefault();
            if (parent is not null)
            {
                dirToParent[dir!] = parent.Id;
            }
        }

        var reassignedCount = 0;
        var processedExtras = 0;
        foreach (var extra in orphanedExtras)
        {
            if (processedExtras > 0 && processedExtras % extraProgressLogStep == 0)
            {
                _logger.LogInformation("Reassigning orphaned extras: {Processed}/{Total}", processedExtras, orphanedExtras.Count);
            }

            processedExtras++;

            if (string.IsNullOrEmpty(extra.Path))
            {
                continue;
            }

            var extraDirectory = System.IO.Path.GetDirectoryName(extra.Path);
            if (!string.IsNullOrEmpty(extraDirectory) && dirToParent.TryGetValue(extraDirectory, out var parentId))
            {
                extra.OwnerId = parentId;
                reassignedCount++;
            }
            else
            {
                extra.OwnerId = null;
            }
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Successfully reassigned {Count} orphaned extras", reassignedCount);
    }

    private async Task PopulatePrimaryVersionIdAsync(JellyfinDbContext context, CancellationToken cancellationToken)
    {
        // Find all alternate version relationships where child's PrimaryVersionId is not set
        // ChildType 2 = LocalAlternateVersion, ChildType 3 = LinkedAlternateVersion
        var alternateVersionLinks = await context.LinkedChildren
            .Where(lc => (lc.ChildType == Jellyfin.Database.Implementations.Entities.LinkedChildType.LocalAlternateVersion
                       || lc.ChildType == Jellyfin.Database.Implementations.Entities.LinkedChildType.LinkedAlternateVersion))
            .Join(
                context.BaseItems,
                lc => lc.ChildId,
                item => item.Id,
                (lc, item) => new { lc.ParentId, lc.ChildId, item.PrimaryVersionId })
            .Where(x => !x.PrimaryVersionId.HasValue || !x.PrimaryVersionId.Value.Equals(x.ParentId))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (alternateVersionLinks.Count == 0)
        {
            _logger.LogInformation("No alternate version items need PrimaryVersionId population, skipping.");
            return;
        }

        _logger.LogInformation("Found {Count} alternate version items that need PrimaryVersionId populated", alternateVersionLinks.Count);

        // Batch-load all child items in a single query
        var childIds = alternateVersionLinks.Select(l => l.ChildId).Distinct().ToList();
        var childItems = await context.BaseItems
            .WhereOneOrMany(childIds, b => b.Id)
            .ToDictionaryAsync(b => b.Id, cancellationToken)
            .ConfigureAwait(false);

        var updatedCount = 0;
        const int linkProgressLogStep = 1000;
        var processedLinks = 0;
        foreach (var link in alternateVersionLinks)
        {
            if (processedLinks > 0 && processedLinks % linkProgressLogStep == 0)
            {
                _logger.LogInformation("Populating PrimaryVersionId: {Processed}/{Total} links", processedLinks, alternateVersionLinks.Count);
            }

            processedLinks++;

            if (childItems.TryGetValue(link.ChildId, out var childItem))
            {
                childItem.PrimaryVersionId = link.ParentId;
                updatedCount++;
            }
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Successfully populated PrimaryVersionId for {Count} alternate version items", updatedCount);
    }
}
