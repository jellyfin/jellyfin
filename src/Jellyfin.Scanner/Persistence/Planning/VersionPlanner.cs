using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Scanner.Aggregation;
using Jellyfin.Scanner.Identity;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.Persistence.Planning;

/// <summary>
/// Plans the other versions and additional parts of videos. They are items of their own, but the earlier stages only list
/// their paths on the video they belong to.
/// </summary>
internal sealed class VersionPlanner
{
    private readonly IItemIdGenerator _ids;
    private readonly IFileComparer _files;
    private readonly IFileSystem _fileSystem;
    private readonly StoredItems _storedItems;
    private readonly CarrierInitializer _initializer;

    /// <summary>
    /// Initializes a new instance of the <see cref="VersionPlanner"/> class.
    /// </summary>
    /// <param name="ids">Creates the IDs of new items.</param>
    /// <param name="files">Compares files with what is stored about them.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="storedItems">The stored items.</param>
    /// <param name="initializer">Knows the date that a new item gets.</param>
    public VersionPlanner(IItemIdGenerator ids, IFileComparer files, IFileSystem fileSystem, StoredItems storedItems, CarrierInitializer initializer)
    {
        _ids = ids;
        _files = files;
        _fileSystem = fileSystem;
        _storedItems = storedItems;
        _initializer = initializer;
    }

    /// <summary>
    /// Adds the versions and parts to the plan.
    /// </summary>
    /// <param name="state">The state of the plan.</param>
    public void AddItems(PlanState state)
    {
        var paths = state.Items.Where(i => i.Container is null).Select(i => i.Item.Path).ToHashSet(StringComparer.Ordinal);
        foreach (var primary in state.Items.ToList())
        {
            if (primary is not { Container: null, Item: Video video })
            {
                continue;
            }

            state.Items.AddRange(video.LocalAlternateVersions.Where(paths.Add).Select(p => Create(primary, video, p, video.GetType(), false)));
            state.Items.AddRange(video.AdditionalParts.Where(paths.Add).Select(p => Create(primary, video, p, typeof(Video), true)));
        }
    }

    /// <summary>
    /// Connects the versions and parts with their video, and keeps versions together whose main one is gone or was moved away.
    /// </summary>
    /// <param name="state">The state of the plan. The IDs of the items have to be final.</param>
    public void Update(PlanState state)
    {
        foreach (var item in state.Items.Where(i => i.Primary is not null && i.IsWritten))
        {
            UpdateOwned(item, item.Primary!);
        }

        var gone = state.Removed.Values.Concat(state.Deleted).OfType<Video>().Where(v => v.ExtraType is null).ToList();
        var demoted = state.Items.Where(i => i is { Primary: not null, IsPart: false, IsWritten: true, WasOwned: false, Stored: not null }).ToList();
        var moved = state.Items.Where(i => i is { IsPart: false, IsWritten: true, HasMoved: true, Item: Video { ExtraType: null } } && (i.HadVersions || i.StoredPrimaryId is not null)).ToList();
        var previousPrimaries = gone.Where(v => IsPrimary(v)).Concat(demoted.Select(i => (Video)i.Stored!)).ToList();
        if (gone.Count == 0 && demoted.Count == 0 && moved.Count == 0)
        {
            return;
        }

        var owned = _storedItems.GetOwned(previousPrimaries.Select(v => v.Id).Concat(moved.Where(i => i.HadVersions).Select(i => i.Id))).ToLookup(i => i.OwnerId);
        var others = _storedItems.GetByIds(
            previousPrimaries.SelectMany(v => v.LinkedAlternateVersions.Select(l => l.ItemId ?? Guid.Empty))
                .Concat(gone.Where(v => !IsPrimary(v)).Select(GetPrimaryId))
                .Concat(moved.Select(i => i.StoredPrimaryId).OfType<Guid>()));

        // Before the others, because what stays behind does not go where the moved one goes.
        SeparateMoved(state, moved, owned, others);

        foreach (var item in demoted)
        {
            var video = (Video)item.Item;
            item.Replacement = item.Primary!.Target;
            var linked = video.LinkedAlternateVersions;
            video.LinkedAlternateVersions = [];
            MoveGroup(state, item.Id, GetLinked(state, linked, others), owned[item.Id], item.Replacement);
        }

        // What takes the place of a main video also gets what pointed to its versions that are gone as well.
        var successors = FindSuccessors(state, gone);
        foreach (var video in gone.OrderBy(v => IsPrimary(v) ? 0 : 1))
        {
            if (!IsPrimary(video))
            {
                RemoveFromPrimary(state, video, others);
                continue;
            }

            var linked = GetLinked(state, video.LinkedAlternateVersions, others);
            var replacement = state.GetReplacement(video.Id) ?? GetSuccessor(video) ?? FindNewPrimary(state, video, linked, owned[video.Id]);
            if (replacement is not null)
            {
                MoveGroup(state, video.Id, linked, owned[video.Id], replacement);
                DeleteRemoved(state, video, replacement);
            }
        }

        PlanItem? GetSuccessor(Video video)
        {
            if (!successors.TryGetValue(video.Id, out var stored))
            {
                return null;
            }

            // Only an item that is saved gets the user data of the one it replaces.
            var successor = state.GetOrAdd(stored).Target;
            successor.IsChanged = true;
            return successor;
        }
    }

    private static bool IsPrimary(Video video) => video.PrimaryVersionId is null && video.OwnerId.Equals(Guid.Empty);

    private static bool IsLocalVersion(BaseItem item, Guid primaryId) => item is Video { ExtraType: null } video && video.PrimaryVersionId is { } id && id.Equals(primaryId);

    private static Guid GetPrimaryId(Video video) => video.PrimaryVersionId ?? video.OwnerId;

    private static void DeleteRemoved(PlanState state, Video video, PlanItem? replacement)
    {
        if (state.Removed.Remove(video.Id))
        {
            state.Delete(video, replacement);
        }
    }

    private static List<BaseItem> GetLinked(PlanState state, IEnumerable<LinkedChild> links, Dictionary<Guid, BaseItem> stored)
        => links
            .Select(l => l.ItemId ?? Guid.Empty)
            .Where(id => !state.IsGone(id) && stored.ContainsKey(id))
            .Select(id => stored[id])
            .ToList();

    private static void SetPrimary(PlanItem item, PlanItem? primary)
    {
        var video = (Video)item.Item;
        item.Set(video.PrimaryVersionId, primary?.Id, video.SetPrimaryVersionId);
        item.Set(video.PresentationUniqueKey, video.CreatePresentationUniqueKey(), v => video.PresentationUniqueKey = v);
    }

    // A file that was moved to another folder is no longer a version of what is still in the old one. The scan did not look at those that
    // stay there, because they did not change.
    private static void SeparateMoved(PlanState state, IEnumerable<PlanItem> moved, ILookup<Guid, BaseItem> owned, Dictionary<Guid, BaseItem> others)
    {
        // These can turn up somewhere else as well. Until then, they are not left behind.
        var missingIds = state.Input.RemovedFiles.Concat(state.Input.MovableFiles).Select(f => f.KnownItemId).OfType<Guid>().ToHashSet();
        foreach (var item in moved)
        {
            if (item.StoredPrimaryId is { } primaryId)
            {
                if (item.Primary?.Id.Equals(primaryId) != true && !missingIds.Contains(primaryId))
                {
                    RemoveFromPrimary(state, primaryId, item.Id, item.StoredPath, others);
                }

                continue;
            }

            var left = owned[item.Id].Where(i => !missingIds.Contains(i.Id) && !state.IsGone(i.Id) && state.FindStored(i.Id) is null).ToList();
            if (left.Where(i => IsLocalVersion(i, item.Id)).MinBy(i => i.Path, IdentityKey.PathComparer) is { } first)
            {
                MoveGroup(state, item.Id, [], left, Promote(state, first));
            }
        }
    }

    private static PlanItem Promote(PlanState state, BaseItem version)
    {
        var item = state.GetOrAdd(version);
        item.Set(item.Item.OwnerId, Guid.Empty, v => item.Item.OwnerId = v);
        SetPrimary(item, null);
        return item;
    }

    private static void RemoveFromPrimary(PlanState state, Video video, Dictionary<Guid, BaseItem> stored)
    {
        if (RemoveFromPrimary(state, GetPrimaryId(video), video.Id, video.Path, stored) is { } primary)
        {
            DeleteRemoved(state, video, primary.Target);
        }
    }

    private static PlanItem? RemoveFromPrimary(PlanState state, Guid primaryId, Guid id, string? path, Dictionary<Guid, BaseItem> stored)
    {
        var primary = state.FindStored(primaryId)
            ?? state.GetReplacement(primaryId)
            ?? (!state.IsGone(primaryId) && stored.TryGetValue(primaryId, out var item) ? state.GetOrAdd(item) : null);
        if (primary?.Item is not Video primaryVideo)
        {
            return null;
        }

        // If the video itself was found by the scan, it already has the right files.
        if (primary.Source is null)
        {
            SetPaths(primary, primaryVideo.LocalAlternateVersions, p => p != path, v => primaryVideo.LocalAlternateVersions = v);
            SetPaths(primary, primaryVideo.AdditionalParts, p => p != path, v => primaryVideo.AdditionalParts = v);
        }

        if (primaryVideo.LinkedAlternateVersions.Any(l => l.ItemId.Equals(id)))
        {
            primaryVideo.LinkedAlternateVersions = primaryVideo.LinkedAlternateVersions.Where(l => !l.ItemId.Equals(id)).ToArray();
            primary.IsChanged = true;
        }

        return primary;
    }

    private static void SetPaths(PlanItem item, string[] current, Func<string, bool> isKept, Action<string[]> setValue)
    {
        if (!current.All(isKept))
        {
            setValue(current.Where(isKept).ToArray());
            item.IsChanged = true;
        }
    }

    // A video is only deleted at the end of its library, because its file could turn up somewhere else. If the scan has found its other
    // versions, they were stored with another main one by then. The video still lists them, which tells what has taken its place.
    private Dictionary<Guid, BaseItem> FindSuccessors(PlanState state, IEnumerable<Video> gone)
    {
        var primaries = gone.Where(v => IsPrimary(v) && v.LocalAlternateVersions.Length > 0).ToList();
        var versions = _storedItems.GetByPaths(primaries.SelectMany(v => v.LocalAlternateVersions));
        var successorIds = new Dictionary<Guid, Guid>();
        foreach (var primary in primaries)
        {
            var version = primary.LocalAlternateVersions
                .SelectMany(p => versions[p])
                .OfType<Video>()
                .FirstOrDefault(v => v.ExtraType is null && !state.IsGone(v.Id) && !IsLocalVersion(v, primary.Id));
            if (version is not null)
            {
                successorIds[primary.Id] = version.PrimaryVersionId ?? version.Id;
            }
        }

        var successors = _storedItems.GetByIds(successorIds.Values);
        return successorIds
            .Where(s => !state.IsGone(s.Value) && successors.ContainsKey(s.Value))
            .ToDictionary(s => s.Key, s => successors[s.Value]);
    }

    // A version that the scan found again knows best which one is the main one now. Otherwise the first one takes over.
    private static PlanItem? FindNewPrimary(PlanState state, Video video, IReadOnlyList<BaseItem> linked, IEnumerable<BaseItem> owned)
    {
        var versions = owned
            .Where(i => IsLocalVersion(i, video.Id) && !state.IsGone(i.Id))
            .OrderBy(i => Array.IndexOf(video.LocalAlternateVersions, i.Path))
            .Concat(linked)
            .ToList();
        var planned = versions.Select(v => state.FindStored(v.Id)).FirstOrDefault(i => i is { Source: not null } or { Primary: not null });
        if (planned is not null)
        {
            return (planned.Primary ?? planned).Target;
        }

        return versions.Count == 0 ? null : Promote(state, versions[0]);
    }

    // Moves everything that belongs to a video over to another one.
    private static void MoveGroup(PlanState state, Guid previousId, IReadOnlyList<BaseItem> linked, IEnumerable<BaseItem> owned, PlanItem primary)
    {
        var video = (Video)primary.Item;
        foreach (var item in linked.Where(i => !i.Id.Equals(primary.Id)))
        {
            SetPrimary(state.GetOrAdd(item), primary);
            if (!video.LinkedAlternateVersions.Any(l => l.ItemId.Equals(item.Id)))
            {
                video.LinkedAlternateVersions = [.. video.LinkedAlternateVersions, new LinkedChild { ItemId = item.Id, Type = LinkedChildType.LinkedAlternateVersion }];
                primary.IsChanged = true;
            }
        }

        if (video.LinkedAlternateVersions.Any(l => l.ItemId.Equals(primary.Id)))
        {
            video.LinkedAlternateVersions = video.LinkedAlternateVersions.Where(l => !l.ItemId.Equals(primary.Id)).ToArray();
            primary.IsChanged = true;
        }

        // What the scan found itself is right already.
        foreach (var stored in owned.Where(i => !state.IsGone(i.Id) && state.FindStored(i.Id) is null))
        {
            var isVersion = IsLocalVersion(stored, previousId);
            if (stored.ExtraType is null && !isVersion)
            {
                continue;
            }

            var item = state.GetOrAdd(stored);
            item.Set(stored.OwnerId, primary.Id, v => stored.OwnerId = v);
            if (isVersion)
            {
                SetPrimary(item, primary);
                if (!video.LocalAlternateVersions.Contains(stored.Path, IdentityKey.PathComparer))
                {
                    video.LocalAlternateVersions = [.. video.LocalAlternateVersions, stored.Path];
                    primary.IsChanged = true;
                }
            }
        }
    }

    private static void CopyMetadata(Video video, BaseItem primary)
    {
        video.Name = primary.Name;
        video.OriginalTitle = primary.OriginalTitle;
        video.ForcedSortName = primary.ForcedSortName;
        video.Overview = primary.Overview;
        video.Tagline = primary.Tagline;
        video.ProductionYear = primary.ProductionYear;
        video.PremiereDate = primary.PremiereDate;
        video.CommunityRating = primary.CommunityRating;
        video.CriticRating = primary.CriticRating;
        video.OfficialRating = primary.OfficialRating;
        video.IndexNumber = primary.IndexNumber;
        video.ParentIndexNumber = primary.ParentIndexNumber;
        video.Genres = primary.Genres;
        video.Studios = primary.Studios;
        video.Tags = primary.Tags;
        video.ProviderIds = new Dictionary<string, string>(primary.ProviderIds, StringComparer.OrdinalIgnoreCase);
        video.ImageInfos = primary.ImageInfos;
        video.DateLastRefreshed = primary.DateLastRefreshed;
    }

    // What the probe found out about the file itself.
    private static void CopyFileInfo(Video video, Video file)
    {
        video.RunTimeTicks = file.RunTimeTicks;
        video.TotalBitrate = file.TotalBitrate;
        video.Container = file.Container;
        video.Width = file.Width;
        video.Height = file.Height;
        video.Timestamp = file.Timestamp;
        video.Video3DFormat = file.Video3DFormat;
        video.DefaultVideoStreamIndex = file.DefaultVideoStreamIndex;
        video.HasSubtitles = file.HasSubtitles;
        video.SubtitleFiles = file.SubtitleFiles;
        video.AudioFiles = file.AudioFiles;
        video.IsShortcut = file.IsShortcut;
        video.ShortcutPath = file.ShortcutPath;

        // The file system does not report the size of a disc folder.
        video.Size ??= file.Size;
    }

    private static ProbedFile? FindProbed(PlanItem primary, string path)
        => primary.Source!.OtherFiles.FirstOrDefault(f => string.Equals(f.Item.Path, path, StringComparison.Ordinal));

    private PlanItem Create(PlanItem primary, Video primaryVideo, string path, Type type, bool isPart)
    {
        var video = (Video)Activator.CreateInstance(type)!;

        // The planner replaces an ID that is used, once it has looked for the stored items.
        video.Id = isPart ? _ids.GetPartId(path) : _ids.Create(path, type, _ => false);
        video.Path = path;
        OtherVideoFile.SetKind(video, primary.Source!.Source, null);

        var info = ListedFile.Get(primary.Source!.Source, path) ?? _fileSystem.GetFileSystemInfo(path);
        video.DateCreated = _initializer.GetDateCreated(info);
        if (info.Exists)
        {
            video.DateModified = info.LastWriteTimeUtc;
            video.Size = info.IsDirectory ? null : info.Length;
        }

        // What was probed can have changed since then.
        if (FindProbed(primary, path) is { HasFailed: false } probed)
        {
            video.DateModified = probed.Item.DateModified;
            video.Size = probed.Item.Size;
        }

        CopyMetadata(video, primaryVideo);
        return new PlanItem(video) { Primary = primary, IsPart = isPart };
    }

    private void UpdateOwned(PlanItem item, PlanItem primary)
    {
        var found = (Video)item.Item;
        var probed = FindProbed(primary, found.Path);
        if (item.Stored is Video stored)
        {
            var isModified = _files.HasChanged(stored.DateModified, stored.Size, found.DateModified, found.Size);
            item.Item = stored;
            item.Set(stored.Path, found.Path, v => stored.Path = v);
            item.IsChanged |= OtherVideoFile.SetKind(stored, primary.Source!.Source, stored);
            if (primary.Source!.MetadataChanged && !stored.IsLocked)
            {
                CopyMetadata(stored, primary.Item);
                item.IsChanged = true;
            }

            SetPaths(item, stored.LocalAlternateVersions, _ => false, v => stored.LocalAlternateVersions = v);
            SetPaths(item, stored.AdditionalParts, _ => false, v => stored.AdditionalParts = v);

            // Without a successful probe the old size and date stay, so that the next scan finds the change again.
            if (probed is { HasFailed: false })
            {
                stored.Size = found.Size;
                stored.DateModified = found.DateModified;
                CopyFileInfo(stored, probed.Item);
                item.Source = CreateSource(item, primary, probed, isModified);
            }
        }
        else
        {
            if (probed is { HasFailed: false })
            {
                CopyFileInfo(found, probed.Item);
            }
            else if (probed is not null)
            {
                // No file has this date, so the next scan sees a changed file.
                found.DateModified = default;
            }

            item.Source = CreateSource(item, primary, probed, false);
        }

        var video = (Video)item.Item;
        item.Set(video.ParentId, primary.Item.ParentId, v => video.ParentId = v);
        item.Set(video.OwnerId, primary.Id, v => video.OwnerId = v);
        item.Set(video.IsInMixedFolder, primary.Item.IsInMixedFolder, v => video.IsInMixedFolder = v);
        if (video is IHasSeries child && primary.Item is IHasSeries primaryChild)
        {
            item.Set(child.SeriesId, primaryChild.SeriesId, v => child.SeriesId = v);
            item.Set(child.SeriesName, primaryChild.SeriesName, v => child.SeriesName = v);
            item.Set(child.SeriesPresentationUniqueKey, primaryChild.SeriesPresentationUniqueKey, v => child.SeriesPresentationUniqueKey = v);
        }

        if (video is Episode episode && primary.Item is Episode primaryEpisode)
        {
            item.Set(episode.SeasonId, primaryEpisode.SeasonId, v => episode.SeasonId = v);
            item.Set(episode.SeasonName, primaryEpisode.SeasonName, v => episode.SeasonName = v);
            item.Set(episode.IndexNumberEnd, primaryEpisode.IndexNumberEnd, v => episode.IndexNumberEnd = v);
        }

        SetPrimary(item, item.IsPart ? null : primary);
    }

    private static EnrichedItem CreateSource(PlanItem item, PlanItem primary, ProbedFile? probed, bool isModified)
        => new()
        {
            Source = new IdentifiedItem { Item = item.Item, ExistingItemId = item.Stored?.Id },
            Item = item.Item,
            People = item.IsPart ? [] : primary.Source!.People,
            MediaStreams = probed?.MediaStreams ?? [],
            Chapters = probed?.Chapters ?? [],
            Attachments = probed?.Attachments ?? [],
            WasProbed = probed is { HasFailed: false },
            WasFileModified = isModified,
            MetadataChanged = true,
            UpdateType = ItemUpdateType.MetadataImport
        };
}
