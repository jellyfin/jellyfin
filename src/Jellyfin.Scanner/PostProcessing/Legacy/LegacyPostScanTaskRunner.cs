#pragma warning disable CS0618 // ILibraryPostScanTask is obsolete, but those of plugins still have to run

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.PostProcessing.Legacy;

/// <summary>
/// Runs the <see cref="ILibraryPostScanTask"/>s after Stage 4, except those of the server whose work Stage 4 does itself.
/// </summary>
/// <remarks>
/// Of the server's own tasks, two are left: the one that gives libraries without an image one, and the one that refreshes the
/// statistics of the database.
/// </remarks>
internal sealed class LegacyPostScanTaskRunner
{
    private static readonly HashSet<string> _replacedTasks = new(StringComparer.Ordinal)
    {
        "Emby.Server.Implementations.Data.CleanDatabaseScheduledTask",
        "Emby.Server.Implementations.Library.SplashscreenPostScanTask",
        "Emby.Server.Implementations.Library.Validators.ArtistsPostScanTask",
        "Emby.Server.Implementations.Library.Validators.CollectionPostScanTask",
        "Emby.Server.Implementations.Library.Validators.GenresPostScanTask",
        "Emby.Server.Implementations.Library.Validators.MusicGenresPostScanTask",
        "Emby.Server.Implementations.Library.Validators.StudiosPostScanTask"
    };

    private readonly Lazy<IReadOnlyList<ILibraryPostScanTask>> _tasks;
    private readonly ILogger<LegacyPostScanTaskRunner> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="LegacyPostScanTaskRunner"/> class.
    /// </summary>
    /// <param name="applicationHost">Finds the tasks.</param>
    /// <param name="logger">The logger.</param>
    public LegacyPostScanTaskRunner(IServerApplicationHost applicationHost, ILogger<LegacyPostScanTaskRunner> logger)
    {
        _tasks = new(() => applicationHost.GetExports<ILibraryPostScanTask>().Where(t => !IsReplaced(t.GetType())).ToList());
        _logger = logger;
    }

    /// <summary>
    /// Gets the full names of the tasks of the server that do not run.
    /// </summary>
    internal static IReadOnlySet<string> ReplacedTasks => _replacedTasks;

    /// <summary>
    /// Runs the tasks one after the other. An error in one does not keep the others from running.
    /// </summary>
    /// <param name="progress">The progress, from 0 to 100.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task RunAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);

        var tasks = _tasks.Value;
        for (var i = 0; i < tasks.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var name = tasks[i].GetType().FullName;
            var start = Stopwatch.GetTimestamp();
            try
            {
                await tasks[i].Run(new TaskProgress(progress, i, tasks.Count), cancellationToken).ConfigureAwait(false);
                _logger.LogInformation("Post-scan task {Name} finished after {Elapsed}", name, Stopwatch.GetElapsedTime(start));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in post-scan task {Name}", name);
            }

            progress.Report(100d * (i + 1) / tasks.Count);
        }
    }

    private static bool IsReplaced(Type type) => type.FullName is { } name && _replacedTasks.Contains(name);

    private sealed class TaskProgress(IProgress<double> total, int index, int count) : IProgress<double>
    {
        public void Report(double value) => total.Report(((100d * index) + Math.Clamp(value, 0, 100)) / count);
    }
}
