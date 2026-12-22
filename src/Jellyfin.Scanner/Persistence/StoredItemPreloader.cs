using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Scanner.Enrichment;
using Jellyfin.Scanner.Persistence.Planning;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Orchestration.Pipeline;

/// <summary>
/// Loads what Stage 3 needs to know about stored items, for many items at once.
/// </summary>
internal sealed class SubtreePreloader
{
    // Everything that is loaded stays in memory until the subtree is stored.
    private const int ItemsPerQuery = 500;

    private readonly StoredItems _storedItems;
    private readonly IPeopleRepository _peopleRepository;
    private readonly PreloadedItems _preloadedItems;

    /// <summary>
    /// Initializes a new instance of the <see cref="SubtreePreloader"/> class.
    /// </summary>
    /// <param name="storedItems">The stored items.</param>
    /// <param name="peopleRepository">The people repository.</param>
    /// <param name="preloadedItems">Takes what was loaded.</param>
    public SubtreePreloader(StoredItems storedItems, IPeopleRepository peopleRepository, PreloadedItems preloadedItems)
    {
        _storedItems = storedItems;
        _peopleRepository = peopleRepository;
        _preloadedItems = preloadedItems;
    }

    /// <summary>
    /// Loads items.
    /// </summary>
    /// <param name="items">The items. Those that are not stored yet are skipped.</param>
    public void Load(IEnumerable<ScanItem> items)
    {
        foreach (var batch in items.Select(i => i.Source).Where(i => i.ExistingItemId is not null).Chunk(ItemsPerQuery))
        {
            // Stage 2.5 and a refresh of stored items have loaded the others already.
            var stored = _storedItems.GetByIds(batch.Where(i => i.File is not null).Select(i => i.ExistingItemId!.Value));
            var people = _peopleRepository.GetPeopleByItems(batch.Where(i => i.Item.SupportsPeople).Select(i => i.ExistingItemId!.Value).Distinct().ToList());

            // Not every folder is summed up, so these are only loaded once one is. The others that are summed up then get theirs too.
            var folders = batch.Where(i => i.IsContainer).Select(i => i.Item).Where(i => i is Folder and not BoxSet).DistinctBy(i => i.Id).ToList();
            var children = new Lazy<ILookup<Guid, BaseItem>>(() => _storedItems.GetFolderContents(folders));
            var episodes = new Lazy<ILookup<Guid, BaseItem>>(() => _storedItems.GetEpisodes(folders.OfType<Season>().Select(s => s.ParentId)));
            var otherFiles = _storedItems.GetByPaths(batch.SelectMany(GetOtherPaths));
            foreach (var item in batch)
            {
                var id = item.ExistingItemId!.Value;
                _preloadedItems.Add(item, new PreloadedItem(
                    stored.GetValueOrDefault(id),
                    people.GetValueOrDefault(id) ?? [],
                    item.IsContainer && item.Item is Folder and not BoxSet ? Read(children, item.Item.Id) : null,
                    item.IsContainer && item.Item is Season season ? Read(episodes, season.ParentId) : null,
                    GetOtherPaths(item).SelectMany(p => otherFiles[p]).OfType<Video>().DistinctBy(v => v.Path, IdentityKey.PathComparer).ToDictionary(v => v.Path, IdentityKey.PathComparer)));
            }
        }
    }

    private static IEnumerable<string> GetOtherPaths(IdentifiedItem item)
        => item.Item is Video video ? video.LocalAlternateVersions.Concat(video.AdditionalParts) : [];

    private static IEnumerable<BaseItem> Read(Lazy<ILookup<Guid, BaseItem>> items, Guid id)
    {
        foreach (var item in items.Value[id])
        {
            yield return item;
        }
    }
}
