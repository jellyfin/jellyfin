using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Jellyfin.Scanner.Aggregation;
using Jellyfin.Scanner.Orchestration.Modes;
using Jellyfin.Scanner.Orchestration.Progress;
using Jellyfin.Scanner.Orchestration.Queue;
using Jellyfin.Scanner.Persistence.Savers;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Orchestration.Pipeline;

/// <summary>
/// Runs one scan from the first stage to the last.
/// </summary>
internal sealed class ScanPipeline : IScanRunner
{
    // Enough to keep Stage 3 busy while a large subtree waits for its last item.
    private const int MaxWaitingSubtrees = 8;

    // Somebody who edits an item needs longer than a refresh of it, so more than one is rare. It must not go on forever, though.
    private const int MaxAttemptsForOutdatedItems = 3;

    private readonly ScanLibraries _libraries;
    private readonly FileSource _fileSource;
    private readonly StoredItemSource _storedItemSource;
    private readonly SubtreeEnricher _enricher;
    private readonly SubtreeWriter _writer;
    private readonly MetadataSaveQueue _savers;
    private readonly UnreadLists _unreadLists;
    private readonly OutdatedItems _outdatedItems;
    private readonly NewNameRefresher _newNames;
    private readonly RefreshReporter _refreshReporter;
    private readonly FileScanScopeFactory _scopes;
    private readonly ExtraOwners _extraOwners;
    private readonly IFileSystem _fileSystem;
    private readonly EnrichmentLimiter _enrichmentLimiter;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ScanPipeline> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ScanPipeline"/> class.
    /// </summary>
    /// <param name="libraries">The libraries.</param>
    /// <param name="fileSource">Finds items on disk.</param>
    /// <param name="storedItemSource">Finds items in the database.</param>
    /// <param name="enricher">Stage 3.</param>
    /// <param name="writer">Stage 4.</param>
    /// <param name="savers">Writes metadata files.</param>
    /// <param name="unreadLists">Has the playlists and box sets that are read at the end.</param>
    /// <param name="outdatedItems">Reads items again that somebody else has saved.</param>
    /// <param name="newNames">Refreshes new genres, studios and artists.</param>
    /// <param name="refreshReporter">Tells the dashboard about the progress.</param>
    /// <param name="scopes">Creates the cache of a scan.</param>
    /// <param name="extraOwners">The links between extras and owners.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="enrichmentLimiter">Limits Stage 3.</param>
    /// <param name="timeProvider">The clock.</param>
    /// <param name="logger">The logger.</param>
    public ScanPipeline(
        ScanLibraries libraries,
        FileSource fileSource,
        StoredItemSource storedItemSource,
        SubtreeEnricher enricher,
        SubtreeWriter writer,
        MetadataSaveQueue savers,
        UnreadLists unreadLists,
        OutdatedItems outdatedItems,
        NewNameRefresher newNames,
        RefreshReporter refreshReporter,
        FileScanScopeFactory scopes,
        ExtraOwners extraOwners,
        IFileSystem fileSystem,
        EnrichmentLimiter enrichmentLimiter,
        TimeProvider timeProvider,
        ILogger<ScanPipeline> logger)
    {
        _libraries = libraries;
        _fileSource = fileSource;
        _storedItemSource = storedItemSource;
        _enricher = enricher;
        _writer = writer;
        _savers = savers;
        _unreadLists = unreadLists;
        _outdatedItems = outdatedItems;
        _newNames = newNames;
        _refreshReporter = refreshReporter;
        _scopes = scopes;
        _extraOwners = extraOwners;
        _fileSystem = fileSystem;
        _enrichmentLimiter = enrichmentLimiter;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    public ScanTargets GetTargets(ScanRequest request) => GetSource(request).GetTargets(request);

    /// <inheritdoc />
    public async Task<ScanResult> RunAsync(ScanRequest request, Action<ScanProgress> report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        using var logScope = _logger.BeginScope("Library scan {ScanId}", request.CorrelationId);
        _logger.LogInformation("Library scan {ScanId} started: {Mode}, {Priority} priority", request.CorrelationId, request.Mode, request.Priority);

        var start = _timeProvider.GetTimestamp();
        var scope = _scopes.Create(request.CorrelationId);
        await using (scope.ConfigureAwait(false))
        {
            var reportedItems = _refreshReporter.Start(request);
            using var progress = new ScanProgressTracker(
                request.CorrelationId,
                p =>
                {
                    // First, so that those who get the percentage can look up the details.
                    report(p);
                    _refreshReporter.Report(reportedItems, p.Percent);
                },
                _timeProvider);
            using var enrichmentLimit = _enrichmentLimiter.Create();
            var run = new ScanRun
            {
                Request = request,
                Scope = scope,
                DirectoryService = new DirectoryService(_fileSystem),
                Progress = progress,
                EnrichmentLimit = enrichmentLimit,
                Totals = new ScanResult { Request = request, StartedUtc = _timeProvider.GetUtcNow().UtcDateTime },
                IsEverythingStored = RequestMerger.IsRefresh(request)
            };

            var (status, error) = await RunAsync(run, cancellationToken).ConfigureAwait(false);
            _refreshReporter.Complete(reportedItems);
            var result = run.Totals with
            {
                Status = status,
                Error = error,
                FilesScanned = run.Progress.Current.FilesFound,
                Duration = _timeProvider.GetElapsedTime(start)
            };
            _logger.LogInformation(
                "Library scan {ScanId} ended after {Duration}: {Status}, {Files} files, {Added} items added, {Updated} updated, {Moved} moved, {Removed} removed, {Queued} post-processing jobs queued",
                request.CorrelationId,
                result.Duration,
                result.Status,
                result.FilesScanned,
                result.ItemsAdded,
                result.ItemsUpdated,
                result.ItemsMoved,
                result.ItemsRemoved,
                run.Progress.Current.QueuedForPostProcessing);
            return result;
        }
    }

    private async Task<(ScanStatus Status, Exception? Error)> RunAsync(ScanRun run, CancellationToken cancellationToken)
    {
        try
        {
            await RunStagesAsync(GetSource(run.Request).ReadAsync(run, cancellationToken), run, cancellationToken).ConfigureAwait(false);

            // Stages 3 and 4 for the playlists and box sets whose items had to be stored first.
            await RunStagesAsync(_unreadLists.Take(run).ToAsyncEnumerable(), run, cancellationToken).ConfigureAwait(false);

            // Stages 3 and 4 again for what somebody else has saved in between.
            for (var attempt = 0; attempt < MaxAttemptsForOutdatedItems && !run.OutdatedItems.IsEmpty; attempt++)
            {
                await RunStagesAsync(_outdatedItems.Take(run).ToAsyncEnumerable(), run, cancellationToken).ConfigureAwait(false);
            }

            foreach (var item in run.OutdatedItems)
            {
                _logger.LogWarning("{Path} is saved by somebody else all the time, so it was not refreshed", item.Source.Item.Path ?? item.Source.Item.Name);
            }

            await CompleteAsync(run, cancellationToken).ConfigureAwait(false);
            return (ScanStatus.Completed, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return (ScanStatus.Cancelled, null);
        }
#pragma warning disable CA1031 // Whoever asked for the scan gets the error with the result.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogError(ex, "Library scan {ScanId} failed", run.Request.CorrelationId);
            return (ScanStatus.Failed, ex);
        }
    }

    private async Task RunStagesAsync(IAsyncEnumerable<Subtree> source, ScanRun run, CancellationToken cancellationToken)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        // Stage 3 (enrichment): the subtrees on their way to Stage 4.
        var subtrees = Channel.CreateBounded<Task<EnrichedSubtree>>(new BoundedChannelOptions(MaxWaitingSubtrees) { SingleReader = true, SingleWriter = true });

        // Stage 4 (persistence): tells the metadata savers that something was committed.
        var commits = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

        var saving = SaveMetadataFilesAsync(commits.Reader);
        try
        {
            // All stages run at the same time, each on the subtrees that the one before is done with.
            await Task.WhenAll(ReadAsync(), WriteAsync()).ConfigureAwait(false);
        }
        finally
        {
            // What is in the database also gets into the files, even if the scan was cancelled.
            commits.Writer.Complete();
            await saving.ConfigureAwait(false);
        }

        // Stages 1 to 2.5 deliver the subtrees, Stage 3 is started for each of them.
        async Task ReadAsync()
        {
            try
            {
                await foreach (var subtree in source.WithCancellation(cancellation.Token).ConfigureAwait(false))
                {
                    // Nothing starts before there is room for it, so nothing gets lost that is still running.
                    await subtrees.Writer.WaitToWriteAsync(cancellation.Token).ConfigureAwait(false);
                    subtrees.Writer.TryWrite(_enricher.EnrichAsync(subtree, run, cancellation.Token));
                }
            }
            catch
            {
                await cancellation.CancelAsync().ConfigureAwait(false);
                throw;
            }
            finally
            {
                subtrees.Writer.Complete();
            }
        }

        // Stage 4: waits for Stage 3 of each subtree and stores them in order. Each commit also queues the jobs of Stage 5.
        async Task WriteAsync()
        {
            try
            {
                await foreach (var enriching in subtrees.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
                {
                    var subtree = await enriching.ConfigureAwait(false);
                    await _writer.WriteAsync(subtree, run, cancellation.Token).ConfigureAwait(false);
                    commits.Writer.TryWrite(true);
                    if (subtree.Source.IsLastOfLibrary)
                    {
                        _extraOwners.Release(run.Scope, subtree.Source.LibraryId);
                        run.Scope.ReleaseContents(subtree.Source.LibraryId);
                    }
                }
            }
            catch
            {
                await cancellation.CancelAsync().ConfigureAwait(false);

                // They use the cache of the scan, which is gone when this returns.
                await foreach (Task subtree in subtrees.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
                {
                    await subtree.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                }

                throw;
            }
        }
    }

    // Stage 4, metadata files: next to the writer, which must not wait for a slow share.
    private async Task SaveMetadataFilesAsync(ChannelReader<bool> commits)
    {
        while (await commits.WaitToReadAsync(CancellationToken.None).ConfigureAwait(false))
        {
            commits.TryRead(out _);
            await SaveMetadataFilesAsync().ConfigureAwait(false);
        }
    }

    private async Task SaveMetadataFilesAsync()
    {
        try
        {
            await _savers.SaveAsync(CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The items are in the database. The files are written with the next change.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _logger.LogError(ex, "Error saving metadata files");
        }
    }

    private async Task CompleteAsync(ScanRun run, CancellationToken cancellationToken)
    {
        // End of Stage 4: what needs all subtrees, such as deleting people that nothing refers to any more.
        if (!RequestMerger.IsRefresh(run.Request))
        {
            await _writer.CompleteAsync(run, cancellationToken).ConfigureAwait(false);
            await SaveMetadataFilesAsync().ConfigureAwait(false);

            // Otherwise there is no new folder either.
            if (run.Totals.ItemsAdded + run.Totals.ItemsMoved > 0)
            {
                await _libraries.UpdateInnerFoldersAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        // Stages 3 and 4 for new genres, studios and artists. Without remote providers, they wait for a scan that has them.
        if (run.Request.Mode is ScanMode.ScanAll or ScanMode.ScanChanged && run.Request.RefreshOptions.EnableRemoteProviders)
        {
            await _newNames.RunAsync(run.DirectoryService, new EndProgress(run.Progress), cancellationToken).ConfigureAwait(false);
        }

        // The jobs of Stage 5 (post-processing) run on their own after the scan.
        run.Progress.SetEndProgress(100);
    }

    // Stage 1 (file scan), Stage 2 (identification) and Stage 2.5 (aggregation) run in the file source.
    // A refresh of stored items skips them and starts with Stage 3.
    private ISubtreeSource GetSource(ScanRequest request) => RequestMerger.IsRefresh(request) ? _storedItemSource : _fileSource;

    /// <summary>
    /// Passes the progress of a step at the end of the scan on at once. <see cref="Progress{T}"/> would do it some time later.
    /// </summary>
    /// <param name="tracker">The progress of the scan.</param>
    private sealed class EndProgress(ScanProgressTracker tracker) : IProgress<double>
    {
        public void Report(double value) => tracker.SetEndProgress(Math.Clamp(value, 0, 99));
    }
}
