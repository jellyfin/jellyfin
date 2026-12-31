#pragma warning disable SA1402, SA1649 // Deliberate violation fixtures are kept together per stage.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Scanner.Tests.Architecture.Violations.Identification;
using MediaBrowser.Controller.Chapters;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Providers.MediaInfo;

namespace Jellyfin.Scanner.Tests.Architecture.Violations.Enrichment;

/// <summary>
/// Violation: a Stage 3 type that saves the item it enriches, inside an async state machine.
/// </summary>
public sealed class ItemSavingEnricher
{
    public static async Task EnrichAsync(BaseItem item, CancellationToken cancellationToken)
    {
        item.Name = item.Name?.Trim();
        await item.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// Violation: a Stage 3 type that queues a legacy refresh.
/// </summary>
public class QueueRefreshingEnricher
{
    private readonly IProviderManager _providerManager;
    private readonly IFileSystem _fileSystem;

    public QueueRefreshingEnricher(IProviderManager providerManager, IFileSystem fileSystem)
    {
        _providerManager = providerManager;
        _fileSystem = fileSystem;
    }

    public void Refresh(Guid id) => _providerManager.QueueRefresh(id, new MetadataRefreshOptions(new DirectoryService(_fileSystem)), RefreshPriority.Normal);
}

/// <summary>
/// Violation: a Stage 3 type that shows an item to the whole server before it is saved.
/// </summary>
public class ParentCachingEnricher
{
    private readonly ILibraryManager _libraryManager;

    public ParentCachingEnricher(ILibraryManager libraryManager)
    {
        _libraryManager = libraryManager;
    }

    public void Enrich(IdentifiedItem item) => _libraryManager.RegisterItem(item.Containers[0].Item);
}

/// <summary>
/// Violation: a Stage 3 type that decides on its own what others can look up.
/// </summary>
public static class ItemSharingEnricher
{
    public static void Enrich(ScanContext context, Action enrich)
    {
        using var connection = context.Scope.Connect();
        enrich();
    }
}

/// <summary>
/// Violation: a Stage 3 type that builds its own pipeline, inside a lambda.
/// </summary>
public sealed class ChannelEnricher
{
    public static Func<Channel<int>> GetFactory() => () => Channel.CreateBounded<int>(1);
}

/// <summary>
/// Violation: a Stage 3 type that stores chapters.
/// </summary>
public static class ChapterSavingEnricher
{
    public static void Enrich(IChapterManager chapters, Video video) => chapters.SaveChapters(video, []);
}

/// <summary>
/// Violation: a Stage 3 type that stores what a user has watched.
/// </summary>
public static class UserDataSavingEnricher
{
    public static void Enrich(IUserDataManager userData, User user, BaseItem item)
        => userData.SaveUserData(user, item, new UserItemData { Key = string.Empty }, UserDataSaveReason.Import, CancellationToken.None);
}

/// <summary>
/// Violation: a Stage 3 type that changes a playlist.
/// </summary>
public static class PlaylistChangingEnricher
{
    public static Task EnrichAsync(IPlaylistManager playlists, string id) => playlists.RemoveItemFromPlaylistAsync(id, []);
}

/// <summary>
/// Violation: a Stage 3 type that adds to a collection.
/// </summary>
public static class CollectionChangingEnricher
{
    public static Task EnrichAsync(ICollectionManager collections, Guid id) => collections.AddToCollectionAsync(id, [id]);
}

/// <summary>
/// Violation: a Stage 3 type that does the work of Stage 5.
/// </summary>
public static class SubtitleDownloadingEnricher
{
    public static Task EnrichAsync(ISubtitleManager subtitles, Video video) => subtitles.DownloadSubtitles(video, string.Empty, CancellationToken.None);
}

/// <summary>
/// Violation: a Stage 3 type that refreshes another item.
/// </summary>
public static class ItemRefreshingEnricher
{
    public static Task EnrichAsync(IItemRefresher refresher, BaseItem item, MetadataRefreshOptions options) => refresher.RefreshAsync(item, options, CancellationToken.None);
}

/// <summary>
/// Violation: a Stage 3 type that starts a scan.
/// </summary>
public static class ScanStartingEnricher
{
    public static Task EnrichAsync(ILibraryScanner scanner) => scanner.RunAsync(new ScanRequest(), null, CancellationToken.None);
}

/// <summary>
/// Violation: a Stage 3 type that deletes what is stored outside the database.
/// </summary>
public static class ExternalDataDeletingEnricher
{
    public static Task EnrichAsync(IExternalDataManager externalData, BaseItem item) => externalData.DeleteExternalItemDataAsync(item, CancellationToken.None);
}

/// <summary>
/// Violation: a Stage 3 type that plans and executes on its own.
/// </summary>
public static class PlanExecutingEnricher
{
    public static async Task EnrichAsync(IPersistencePlanner planner, IPersistenceExecutor executor, PersistenceInput input)
    {
        var plan = await planner.CreatePlanAsync(input, new ScanRequest(), CancellationToken.None).ConfigureAwait(false);
        await executor.ExecuteAsync(plan, CancellationToken.None).ConfigureAwait(false);
    }
}

/// <summary>
/// Violation: a Stage 3 type that creates an item through its parent.
/// </summary>
public static class ChildAddingEnricher
{
    public static void Enrich(Folder folder, BaseItem child) => folder.AddChild(child);
}

/// <summary>
/// Violation: a Stage 3 type that starts tasks and only awaits them later.
/// </summary>
public static class TaskCollectingEnricher
{
    public static async Task EnrichAllAsync(IEnumerable<Func<Task>> work)
    {
        var running = work.Select(async w => await w().ConfigureAwait(false)).ToList();
        foreach (var task in running)
        {
            await task.ConfigureAwait(false);
        }
    }
}

/// <summary>
/// Violation: a Stage 3 type that runs a class of the server that does the work of Stage 5.
/// </summary>
public static class ScheduledTaskEnricher
{
    public static Task EnrichAsync(SubtitleScheduledTask task) => task.ExecuteAsync(new Progress<double>(), CancellationToken.None);
}

/// <summary>
/// Violation: a Stage 3 type that starts a task by hand.
/// </summary>
public static class TaskStartingEnricher
{
    public static void Enrich(Task task) => task.Start();
}

/// <summary>
/// Violation: a type that uses a <see cref="Lock"/>.
/// </summary>
public class LockingEnricher
{
    private readonly Lock _lock = new();

    public int Count { get; private set; }

    public void Enrich()
    {
        lock (_lock)
        {
            Count++;
        }
    }
}

/// <summary>
/// Violation: a type that locks an object.
/// </summary>
public class MonitorEnricher
{
    private readonly List<string> _names = [];

    public void Enrich(string name)
    {
        lock (_names)
        {
            _names.Add(name);
        }
    }
}

/// <summary>
/// Violation: a Stage 3 type that uses a class of Stage 2 to find something out again.
/// </summary>
public static class IdentifyingEnricher
{
    public static BaseItem Enrich(string path) => CarrierCreatingClassifier.Classify(path);
}
