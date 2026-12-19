using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
#if NEW_SCANNER
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
#endif

namespace Jellyfin.Scanner.Benchmarks.Plugin;

/// <summary>
/// Does one thing after the server has started, as the environment says, and stops the server again.
/// </summary>
/// <remarks>
/// Both servers run the same code, except for how a scan starts and ends.
/// </remarks>
public sealed class BenchmarkService : BackgroundService
{
    private static readonly string[] _itemTypes =
    [
        "Movie", "Trailer", "Video", "Series", "Season", "Episode", "MusicArtist", "MusicAlbum", "Audio", "Person",
        "Genre", "MusicGenre", "Studio", "BoxSet", "MusicVideo", "Book", "AudioBook"
    ];

    private static readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    private readonly IServerApplicationHost _applicationHost;
    private readonly IServerConfigurationManager _configurationManager;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly ILibraryManager _libraryManager;
    private readonly IProviderManager _providerManager;
    private readonly ITaskManager _taskManager;
    private readonly ILogger<BenchmarkService> _logger;
    private readonly IServiceProvider _services;

    /// <summary>
    /// Initializes a new instance of the <see cref="BenchmarkService"/> class.
    /// </summary>
    /// <param name="applicationHost">The server.</param>
    /// <param name="configurationManager">The configuration manager.</param>
    /// <param name="lifetime">Stops the server.</param>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="providerManager">The provider manager.</param>
    /// <param name="taskManager">The task manager.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="services">Has what only one of the servers knows.</param>
    public BenchmarkService(
        IServerApplicationHost applicationHost,
        IServerConfigurationManager configurationManager,
        IHostApplicationLifetime lifetime,
        ILibraryManager libraryManager,
        IProviderManager providerManager,
        ITaskManager taskManager,
        ILogger<BenchmarkService> logger,
        IServiceProvider services)
    {
        _applicationHost = applicationHost;
        _configurationManager = configurationManager;
        _lifetime = lifetime;
        _libraryManager = libraryManager;
        _providerManager = providerManager;
        _taskManager = taskManager;
        _logger = logger;
        _services = services;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!_applicationHost.CoreStartupHasCompleted)
            {
                await Task.Delay(200, stoppingToken).ConfigureAwait(false);
            }

            if (GetSetting("ACTION") == "setup")
            {
                await SetUpAsync(GetSetting("MEDIA")).ConfigureAwait(false);
            }
            else
            {
                await Task.Delay(TimeSpan.FromSeconds(int.Parse(GetSetting("IDLE"), null)), stoppingToken).ConfigureAwait(false);
                var result = await MeasureAsync(GetSetting("MODE"), stoppingToken).ConfigureAwait(false);
                await File.WriteAllTextAsync(GetSetting("RESULT"), JsonSerializer.Serialize(result, _jsonOptions), stoppingToken).ConfigureAwait(false);
            }
        }
#pragma warning disable CA1031 // The runner sees that there is no result, and the reason in the log.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogError(ex, "Benchmark failed");
        }

        _lifetime.StopApplication();
    }

    private static string GetSetting(string name)
        => Environment.GetEnvironmentVariable("SCANNER_BENCHMARK_" + name) ?? throw new InvalidOperationException($"{name} is not set.");

    private async Task SetUpAsync(string mediaPath)
    {
        // Nothing else may run, neither now nor when the server starts again.
        foreach (var task in _taskManager.ScheduledTasks)
        {
            task.Triggers = [];
        }

        // Items that are in no library, such as people, only have the options of the server.
        var providers = _providerManager.GetAllMetadataPlugins().SelectMany(p => p.Plugins).ToList();
        var metadataFetchers = providers.Where(p => p.Type == MetadataPluginType.MetadataFetcher).Select(p => p.Name).Distinct().ToArray();
        var imageFetchers = providers.Where(p => p.Type == MetadataPluginType.ImageFetcher).Select(p => p.Name).Distinct().ToArray();
        _configurationManager.Configuration.MetadataOptions = Array.ConvertAll(
            _itemTypes,
            t => new MetadataOptions { ItemType = t, DisabledMetadataFetchers = metadataFetchers, DisabledImageFetchers = imageFetchers });
        _configurationManager.SaveConfiguration();
#if NEW_SCANNER
        _configurationManager.SaveConfiguration("scanner", new ScannerOptions { UseNewScanner = true });
#endif

        await AddLibraryAsync("Shows", CollectionTypeOptions.tvshows, mediaPath).ConfigureAwait(false);
        await AddLibraryAsync("Music", CollectionTypeOptions.music, mediaPath).ConfigureAwait(false);
        await AddLibraryAsync("Movies", CollectionTypeOptions.movies, mediaPath).ConfigureAwait(false);
    }

    private Task AddLibraryAsync(string name, CollectionTypeOptions type, string mediaPath)
        => _libraryManager.AddVirtualFolder(
            name,
            type,
            new LibraryOptions
            {
                EnableRealtimeMonitor = false,
                EnableLUFSScan = false,
                EnableChapterImageExtraction = false,
                EnableTrickplayImageExtraction = false,
                MetadataSavers = [],
                PathInfos = [new MediaPathInfo(Path.Combine(mediaPath, name))],

                // A type without options gets its metadata from the internet.
                TypeOptions = Array.ConvertAll(_itemTypes, t => new TypeOptions { Type = t })
            },
            refreshLibrary: false);

    private async Task<Dictionary<string, object>> MeasureAsync(string mode, CancellationToken cancellationToken)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        using var database = new DatabaseCounter();
        using var process = new ProcessCounter();
        var heapBefore = GC.GetTotalMemory(false);
        var rssBefore = ProcessCounter.ReadStatus("VmRSS");
        database.Start();

        // Whoever traces the system calls finds the start and the end by these.
        File.Exists("/scanner-benchmark-start");
        var before = ProcessCounter.Read();
        var start = Stopwatch.GetTimestamp();
        var status = await ScanAsync(mode, cancellationToken).ConfigureAwait(false);
        var elapsed = Stopwatch.GetElapsedTime(start);
        var after = ProcessCounter.Read();
        var databaseValues = database.Read();
        File.Exists("/scanner-benchmark-end");

        var result = new Dictionary<string, object>
        {
            ["status"] = status,
            ["seconds"] = elapsed.TotalSeconds,
            ["peakRssBytes"] = ProcessCounter.ReadStatus("VmHWM"),
            ["peakHeapBytes"] = process.PeakHeap,
            ["rssBeforeBytes"] = rssBefore,
            ["heapBeforeBytes"] = heapBefore
        };
        foreach (var (name, value) in after)
        {
            result[name] = value - before[name];
        }

        foreach (var (name, value) in databaseValues)
        {
            result[name] = value;
        }

#if NEW_SCANNER
        var postProcessing = _services.GetRequiredService<IPostProcessingQueue>();
        result["postProcessingJobs"] = await postProcessing.GetPendingCountAsync(null, cancellationToken).ConfigureAwait(false);
        var left = await WaitForPostProcessingAsync(postProcessing, cancellationToken).ConfigureAwait(false);
        result["postProcessingJobsLeft"] = left;
        result["secondsWithPostProcessing"] = Stopwatch.GetElapsedTime(start).TotalSeconds;
#endif
        return result;
    }

#if NEW_SCANNER
    private async Task<string> ScanAsync(string mode, CancellationToken cancellationToken)
    {
        var request = new ScanRequest { Mode = Enum.Parse<ScanMode>(mode) };
        var result = await _services.GetRequiredService<ILibraryScanner>().RunAsync(request, null, cancellationToken).ConfigureAwait(false);
        return result.Status.ToString();
    }

    // Jobs that fail are tried again later, so this only waits while the number gets smaller.
    private static async Task<int> WaitForPostProcessingAsync(IPostProcessingQueue postProcessing, CancellationToken cancellationToken)
    {
        var lowest = int.MaxValue;
        var lastChange = Stopwatch.GetTimestamp();
        while (true)
        {
            var count = await postProcessing.GetPendingCountAsync(null, cancellationToken).ConfigureAwait(false);
            if (count < lowest)
            {
                lowest = count;
                lastChange = Stopwatch.GetTimestamp();
            }

            if (count == 0 || Stopwatch.GetElapsedTime(lastChange) > TimeSpan.FromMinutes(1))
            {
                return count;
            }

            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        }
    }
#else
    private async Task<string> ScanAsync(string mode, CancellationToken cancellationToken)
    {
        // The old scanner has only one mode.
        _logger.LogInformation("Scan for the scenario that the new scanner runs as {Mode}", mode);
        var task = _taskManager.ScheduledTasks.Single(t => t.ScheduledTask.Key == "RefreshLibrary");
        var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnCompleted(object? sender, TaskCompletionEventArgs e)
        {
            if (e.Task.Id == task.Id)
            {
                completion.TrySetResult(e.Result.Status.ToString());
            }
        }

        _taskManager.TaskCompleted += OnCompleted;
        try
        {
            _taskManager.QueueScheduledTask(task.ScheduledTask, new TaskOptions());
            return await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _taskManager.TaskCompleted -= OnCompleted;
        }
    }
#endif
}
