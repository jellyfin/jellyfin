#pragma warning disable SA1402, SA1649 // Deliberate violation fixtures are kept together per stage.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.EntityFrameworkCore;

namespace Jellyfin.Scanner.Tests.Architecture.Violations.Persistence;

/// <summary>
/// Violation: Stage 4 is a single writer and must not push work to the thread pool.
/// </summary>
public static class TaskRunPlanner
{
    public static Task PlanAsync() => Task.Run(() => { });
}

/// <summary>
/// Violation: a Stage 4 type that invents an ID.
/// </summary>
public static class IdCreatingPlanner
{
    public static void Plan(BaseItem item) => item.Id = Guid.NewGuid();
}

/// <summary>
/// Violation: a Stage 4 type that takes items with the same ID for the same.
/// </summary>
public static class ItemComparingPlanner
{
    public static IEnumerable<BaseItem> Plan(IEnumerable<BaseItem> items, IEnumerable<BaseItem> stored) => items.Except(stored);
}

/// <summary>
/// Violation: a Stage 4 type that finds items by equality.
/// </summary>
public static class ItemKeyedPlanner
{
    public static bool Plan(Video item, IEnumerable<Video> stored) => stored.ToDictionary(v => v, v => v.Path).ContainsKey(item);
}

/// <summary>
/// Violation: a Stage 4 type that searches a list for an equal item.
/// </summary>
public static class ItemListSearchingPlanner
{
    public static bool Plan(BaseItem item, IEnumerable<BaseItem> stored) => stored.ToList().Contains(item);
}

/// <summary>
/// Violation: a Stage 4 type that saves people past the executor.
/// </summary>
public static class PeopleSavingPlanner
{
    public static void Plan(IPeopleRepository people, Guid id) => people.UpdatePeople(id, []);
}

/// <summary>
/// Violation: a Stage 4 type that saves streams past the executor.
/// </summary>
public static class StreamSavingPlanner
{
    public static void Plan(IMediaStreamRepository streams, Guid id) => streams.SaveMediaStreams(id, [], CancellationToken.None);
}

/// <summary>
/// Violation: a Stage 4 type that writes to the tables itself.
/// </summary>
public static class TableWritingPlanner
{
    public static void Plan(IDbContextFactory<JellyfinDbContext> factory)
    {
        using var context = factory.CreateDbContext();
        context.BaseItems.ExecuteDelete();
    }
}

/// <summary>
/// Violation: a Stage 4 type that asks an online provider.
/// </summary>
public static class OnlinePlanner
{
    public static Task<MetadataResult<Movie>> AskAsync(IRemoteMetadataProvider<Movie, MovieInfo> provider, MovieInfo info) => provider.GetMetadata(info, CancellationToken.None);
}

/// <summary>
/// Violation: a Stage 4 type that starts another scan.
/// </summary>
public static class ScanStartingPlanner
{
    public static Task PlanAsync(ILibraryScanner scanner) => scanner.QueueScan(new ScanRequest());
}
