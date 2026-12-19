#pragma warning disable CS0618 // This is about the obsolete ILibraryPostScanTask

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.Data;
using Emby.Server.Implementations.Library.Validators;
using Jellyfin.Scanner.PostProcessing.Legacy;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Providers.Plugins.Tmdb.TV;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.PostProcessing;

/// <summary>
/// The post-scan tasks of plugins and the server run after a scan.
/// </summary>
public class LegacyPostScanTaskTests
{
    /// <summary>
    /// What the server does itself belongs into Stage 4 or Stage 5, so nothing may be added here without a reason.
    /// </summary>
    [Fact]
    public void Server_HasFewTasks()
        => Assert.Equal(
            [nameof(CollectionPosterVerifyPostScanTask), nameof(RefreshDatabaseStatisticsPostScanTask), nameof(TmdbMissingEpisodesPostScanTask)],
            new[] { typeof(CollectionPosterVerifyPostScanTask), typeof(TmdbMissingEpisodesPostScanTask) }
                .SelectMany(t => t.Assembly.GetTypes())
                .Where(t => t is { IsClass: true, IsAbstract: false } && t.IsAssignableTo(typeof(ILibraryPostScanTask)))
                .Select(t => t.Name)
                .Order());

    [Fact]
    public async Task FailingTask_DoesNotStopTheOthers()
    {
        var last = new PluginTask();

        await CreateRunner([new PluginTask { OnRun = () => throw new InvalidOperationException("Broken") }, last]).RunAsync(new Progress<double>(), TestContext.Current.CancellationToken);

        Assert.Equal(1, last.Runs);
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

    private static LegacyPostScanTaskRunner CreateRunner(IReadOnlyCollection<ILibraryPostScanTask> tasks)
    {
        var applicationHost = new Mock<IServerApplicationHost>();
        applicationHost.Setup(h => h.GetExports<ILibraryPostScanTask>(It.IsAny<bool>())).Returns(tasks);
        return new LegacyPostScanTaskRunner(applicationHost.Object, NullLogger<LegacyPostScanTaskRunner>.Instance);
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
