#pragma warning disable CS0618 // This is about the obsolete ILibraryPostScanTask

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.Data;
using Emby.Server.Implementations.Library.Validators;
using Jellyfin.Scanner.PostProcessing.Legacy;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.PostProcessing;

/// <summary>
/// The post-scan tasks of plugins run after a scan. Those of the server do not, except for two.
/// </summary>
public class LegacyPostScanTaskTests
{
    private static readonly Type[] _keptTasks = [typeof(CollectionPosterVerifyPostScanTask), typeof(RefreshDatabaseStatisticsPostScanTask)];

    private static IReadOnlyList<Type> CoreTasks { get; } = typeof(CollectionPosterVerifyPostScanTask).Assembly.GetTypes()
        .Where(t => t is { IsClass: true, IsAbstract: false } && t.IsAssignableTo(typeof(ILibraryPostScanTask)))
        .ToList();

    [Fact]
    public void EveryTaskOfTheServer_IsReplacedOrKept()
        => Assert.Equal(
            CoreTasks.Except(_keptTasks).Select(t => t.FullName).Order(),
            LegacyPostScanTaskRunner.ReplacedTasks.Order());

    [Fact]
    public async Task TaskOfPlugin_RunsAndThoseOfTheServerDoNot()
    {
        // They have no services, so each of them that runs fails.
        var tasks = CoreTasks.Select(t => (ILibraryPostScanTask)RuntimeHelpers.GetUninitializedObject(t)).ToList();
        var plugin = new PluginTask();
        tasks.Add(plugin);
        var logger = new Mock<ILogger<LegacyPostScanTaskRunner>>();

        await CreateRunner(tasks, logger.Object).RunAsync(new Progress<double>(), TestContext.Current.CancellationToken);

        Assert.Equal(1, plugin.Runs);
        var failed = logger.Invocations
            .Where(i => i.Method.Name == nameof(ILogger.Log) && (LogLevel)i.Arguments[0] == LogLevel.Error)
            .Select(i => i.Arguments[2].ToString()!.Split(' ')[^1]);
        Assert.Equal(_keptTasks.Select(t => t.FullName).Order(), failed.Order());
    }

    [Fact]
    public async Task Progress_CoversAllTasks()
    {
        var reported = new List<double>();
        var progress = new Mock<IProgress<double>>();
        progress.Setup(p => p.Report(It.IsAny<double>())).Callback(reported.Add);

        await CreateRunner([new PluginTask(), new PluginTask()]).RunAsync(progress.Object, TestContext.Current.CancellationToken);

        Assert.Equal([25, 50, 75, 100], reported);
    }

    [Fact]
    public async Task Cancellation_StopsTheTasksAfterIt()
    {
        using var cancellation = new CancellationTokenSource();
        var first = new PluginTask { OnRun = cancellation.Cancel };
        var second = new PluginTask();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateRunner([first, second]).RunAsync(new Progress<double>(), cancellation.Token));

        Assert.Equal((1, 0), (first.Runs, second.Runs));
    }

    private static LegacyPostScanTaskRunner CreateRunner(IReadOnlyCollection<ILibraryPostScanTask> tasks, ILogger<LegacyPostScanTaskRunner>? logger = null)
    {
        var applicationHost = new Mock<IServerApplicationHost>();
        applicationHost.Setup(h => h.GetExports<ILibraryPostScanTask>(It.IsAny<bool>())).Returns(tasks);
        return new LegacyPostScanTaskRunner(applicationHost.Object, logger ?? NullLogger<LegacyPostScanTaskRunner>.Instance);
    }

    private sealed class PluginTask : ILibraryPostScanTask
    {
        public int Runs { get; private set; }

        public Action? OnRun { get; init; }

        public Task Run(IProgress<double> progress, CancellationToken cancellationToken)
        {
            Runs++;
            OnRun?.Invoke();
            progress.Report(50);
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }
}
