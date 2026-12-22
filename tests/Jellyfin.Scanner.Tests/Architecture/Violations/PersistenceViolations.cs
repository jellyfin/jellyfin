#pragma warning disable SA1402, SA1649 // Deliberate violation fixtures are kept together per stage.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;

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
