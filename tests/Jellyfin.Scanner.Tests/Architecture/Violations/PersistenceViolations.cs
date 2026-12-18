#pragma warning disable SA1402, SA1649 // Deliberate violation fixtures are kept together per stage.

using System.Threading.Tasks;

namespace Jellyfin.Scanner.Tests.Architecture.Violations.Persistence;

/// <summary>
/// Violation: Stage 4 is a single writer and must not push work to the thread pool.
/// </summary>
public static class TaskRunPlanner
{
    public static Task PlanAsync() => Task.Run(() => { });
}
