#pragma warning disable RS0030 // Do not use banned APIs

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Extensions;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Playlists;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using BaseItemDto = MediaBrowser.Controller.Entities.BaseItem;
using DbLinkedChildType = Jellyfin.Database.Implementations.Entities.LinkedChildType;
using LinkedChildType = MediaBrowser.Controller.Entities.LinkedChildType;

namespace Jellyfin.Server.Implementations.Item;

/// <summary>
/// Saves the links between items: what is in a collection or playlist, and the alternate versions of a video.
/// </summary>
internal sealed class LinkedChildWriter
{
    private readonly JellyfinDbContext _context;
    private readonly ILogger _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="LinkedChildWriter"/> class.
    /// </summary>
    /// <param name="context">The database context. The caller owns the transaction.</param>
    /// <param name="logger">The logger.</param>
    public LinkedChildWriter(JellyfinDbContext context, ILogger logger)
    {
        _context = context;
        _logger = logger;
    }

    /// <summary>
    /// Replaces the stored links of items that have been saved.
    /// </summary>
    /// <param name="items">The items.</param>
    /// <returns>The IDs of the local versions that no longer belong to one of the videos.</returns>
    public IReadOnlyList<Guid> Save(IReadOnlyList<BaseItemDto> items)
    {
        // A container that was never hydrated cannot be used to rewrite its links: its empty
        // array means "unknown", so clearing the stored rows would silently empty the item.
        var folders = items.OfType<Folder>().Where(f => f.LinkedChildrenLoaded).ToList();
        var videos = items.OfType<Video>().ToList();
        var parentIds = folders.Select(f => f.Id).Concat(videos.Select(v => v.Id)).ToList();
        if (parentIds.Count == 0)
        {
            return [];
        }

        var storedLinks = _context.LinkedChildren.WhereOneOrMany(parentIds, e => e.ParentId).ToList().ToLookup(e => e.ParentId);
        foreach (var folder in folders)
        {
            _context.LinkedChildren.RemoveRange(storedLinks[folder.Id]);
        }

        // A video only owns its alternate version links; any other link on that parent is
        // written as that of a folder and must survive.
        foreach (var video in videos)
        {
            _context.LinkedChildren.RemoveRange(storedLinks[video.Id].Where(e => e.ChildType is DbLinkedChildType.LocalAlternateVersion or DbLinkedChildType.LinkedAlternateVersion));
        }

        _context.SaveChanges();

        var targets = FindTargets(folders, videos);
        foreach (var folder in folders)
        {
            AddChildren(folder, targets);
        }

        var versionsByVideo = videos.ToDictionary(v => v.Id, v => AddVersions(v, targets));
        SetPrimaryVersion(videos, versionsByVideo);
        _context.SaveChanges();

        return FindDroppedVersions(videos, versionsByVideo, storedLinks);
    }

    private static Guid? GetItemId(LinkedChild child)
        => child.ItemId is { } id && !id.IsEmpty() ? id : null;

#pragma warning disable CS0618 // Type or member is obsolete - legacy path resolution for old data
    private static string? GetPath(LinkedChild child) => string.IsNullOrEmpty(child.Path) ? null : child.Path;

    private static Guid? GetLibraryItemId(LinkedChild child)
        => Guid.TryParse(child.LibraryItemId, out var id) && !id.IsEmpty() ? id : null;
#pragma warning restore CS0618

    private static Guid? Resolve(LinkedChild child, Targets targets)
    {
        // A LinkedChild's ItemId is only a cache.
        var itemId = GetItemId(child);
        if (itemId is { } id && targets.Ids.Contains(id))
        {
            return id;
        }

        return GetPath(child) is { } path && targets.IdsByPath.TryGetValue(path, out var pathId)
            ? pathId
            : GetLibraryItemId(child) ?? itemId;
    }

    private Targets FindTargets(List<Folder> folders, List<Video> videos)
    {
        var children = folders.SelectMany(f => f.LinkedChildren).ToList();
        var ids = children.Select(GetItemId)
            .Concat(children.Select(GetLibraryItemId))
            .Concat(videos.SelectMany(v => v.LinkedAlternateVersions).Select(GetItemId))
            .OfType<Guid>()
            .Distinct()
            .ToList();
        var storedIds = ids.Count == 0 ? [] : _context.BaseItems.WhereOneOrMany(ids, e => e.Id).Select(e => e.Id).ToHashSet();

        var paths = children
            .Where(c => GetItemId(c) is not { } id || !storedIds.Contains(id))
            .Select(GetPath)
            .Concat(videos.SelectMany(v => v.LocalAlternateVersions))
            .Where(p => !string.IsNullOrEmpty(p))
            .Distinct()
            .ToList();
        var idsByPath = paths.Count == 0
            ? []
            : _context.BaseItems
                .WhereOneOrMany(paths, e => e.Path)
                .Select(e => new { e.Path, e.Id })
                .AsEnumerable()
                .GroupBy(e => e.Path!)
                .ToDictionary(g => g.Key, g => g.First().Id);

        storedIds.UnionWith(idsByPath.Values);
        return new Targets(storedIds, idsByPath);
    }

    private void AddChildren(Folder folder, Targets targets)
    {
        var children = folder.LinkedChildren
            .Select(c => (Child: c, Id: Resolve(c, targets)))
            .Where(c => c.Id is not null)
            .Select(c => (c.Child, Id: c.Id!.Value));

        // Playlists may legitimately contain the same item multiple times (e.g. a song repeated
        // in an .m3u file). Every other container type keeps a single entry per child.
        if (folder is not Playlist)
        {
            children = children.GroupBy(c => c.Id).Select(g => g.Last());
        }

        var sortOrder = 0;
        foreach (var (child, id) in children)
        {
            if (!targets.Ids.Contains(id))
            {
                _logger.LogWarning(
                    "Skipping LinkedChild for parent {ParentName} ({ParentId}): child item {ChildId} (path {ChildPath}) does not exist in database",
                    folder.Name,
                    folder.Id,
                    id,
                    GetPath(child) ?? "unknown");
                continue;
            }

            AddLink(folder.Id, id, child.Type, sortOrder++);
        }
    }

    private HashSet<Guid> AddVersions(Video video, Targets targets)
    {
        // Local (file-based) relationships take priority over linked (user-merged) ones, matching the
        // LinkedChildren migration.
        var versions = video.LocalAlternateVersions
            .Where(p => !string.IsNullOrEmpty(p) && targets.IdsByPath.ContainsKey(p))
            .Select(p => (Id: targets.IdsByPath[p], Type: LinkedChildType.LocalAlternateVersion))
            .Concat(video.LinkedAlternateVersions
                .Select(GetItemId)
                .OfType<Guid>()
                .Select(id => (Id: id, Type: LinkedChildType.LinkedAlternateVersion)))
            .DistinctBy(v => v.Id);

        var ids = new HashSet<Guid>();
        foreach (var (id, type) in versions)
        {
            if (!targets.Ids.Contains(id))
            {
                _logger.LogWarning(
                    "Skipping alternate version for video {VideoName} ({VideoId}): child item {ChildId} does not exist in database",
                    video.Name,
                    video.Id,
                    id);
                continue;
            }

            AddLink(video.Id, id, type, ids.Count);
            ids.Add(id);
        }

        return ids;
    }

    private void SetPrimaryVersion(List<Video> videos, Dictionary<Guid, HashSet<Guid>> versionsByVideo)
    {
        var primaries = new Dictionary<Guid, Video>();
        foreach (var video in videos)
        {
            foreach (var id in versionsByVideo[video.Id])
            {
                // A video listed among its own versions would be pointed at itself.
                if (!id.Equals(video.Id) && !id.Equals(video.PrimaryVersionId))
                {
                    primaries[id] = video;
                }
            }
        }

        if (primaries.Count == 0)
        {
            return;
        }

        var demoted = _context.BaseItems
            .WhereOneOrMany(primaries.Keys.ToList(), e => e.Id)
            .AsEnumerable()
            .Where(e => !primaries[e.Id].Id.Equals(e.PrimaryVersionId))
            .ToList();
        foreach (var version in demoted)
        {
            var primaryId = primaries[version.Id].Id;
            version.PrimaryVersionId = primaryId;

            // Mirrors Video.CreatePresentationUniqueKey, so presentation-key grouping
            // collapses the version onto its primary as well.
            version.PresentationUniqueKey = primaryId.ToString("N", CultureInfo.InvariantCulture);
        }

        if (demoted.Count > 0)
        {
            _logger.LogInformation("Set PrimaryVersionId on {Count} alternate versions", demoted.Count);
        }
    }

    // A previously linked local version that is no longer present becomes orphaned.
    private List<Guid> FindDroppedVersions(List<Video> videos, Dictionary<Guid, HashSet<Guid>> versionsByVideo, ILookup<Guid, LinkedChildEntity> storedLinks)
    {
        var droppedIds = videos
            .SelectMany(v => storedLinks[v.Id].Where(e => e.ChildType == DbLinkedChildType.LocalAlternateVersion && !versionsByVideo[v.Id].Contains(e.ChildId)))
            .Select(e => (VersionId: e.ChildId, VideoId: e.ParentId))
            .ToHashSet();
        if (droppedIds.Count == 0)
        {
            return [];
        }

        return _context.BaseItems
            .WhereOneOrMany(droppedIds.Select(d => d.VersionId).Distinct().ToList(), e => e.Id)
            .AsEnumerable()
            .Where(e => e.OwnerId is { } ownerId && droppedIds.Contains((e.Id, ownerId)))
            .Select(e => e.Id)
            .ToList();
    }

    private void AddLink(Guid parentId, Guid childId, LinkedChildType type, int sortOrder)
        => _context.LinkedChildren.Add(new LinkedChildEntity
        {
            ParentId = parentId,
            ChildId = childId,
            ChildType = (DbLinkedChildType)type,
            SortOrder = sortOrder
        });

    /// <summary>
    /// The stored items that links can point at.
    /// </summary>
    /// <param name="Ids">The IDs of those that exist.</param>
    /// <param name="IdsByPath">The IDs by path, for links that only have a path.</param>
    private sealed record Targets(HashSet<Guid> Ids, Dictionary<string, Guid> IdsByPath);
}
