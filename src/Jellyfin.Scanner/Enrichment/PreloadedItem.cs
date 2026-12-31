using System.Collections.Generic;
using MediaBrowser.Controller.Entities;
using VideoItem = MediaBrowser.Controller.Entities.Video;

namespace Jellyfin.Scanner.Enrichment;

/// <summary>
/// What is stored about an item.
/// </summary>
/// <param name="Item">The stored item, or <c>null</c> if it is gone.</param>
/// <param name="People">Its people.</param>
/// <param name="Children">What is directly in it, or <c>null</c> if it is not a folder. Loaded for many folders when one of them is read.</param>
/// <param name="Episodes">The episodes of its series if it is a season, otherwise <c>null</c>. Loaded for many series when one of them is read.</param>
/// <param name="OtherFiles">The stored versions and parts of a video, by path.</param>
internal sealed record PreloadedItem(
    BaseItem? Item,
    IReadOnlyList<PersonInfo> People,
    IEnumerable<BaseItem>? Children = null,
    IEnumerable<BaseItem>? Episodes = null,
    IReadOnlyDictionary<string, VideoItem>? OtherFiles = null);
