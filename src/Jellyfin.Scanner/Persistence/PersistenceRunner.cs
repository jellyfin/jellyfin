using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Persistence;

/// <summary>
/// Stage 4: plans a subtree, lets the aggregators add to the plan, and writes it.
/// </summary>
internal sealed class PersistenceRunner
{
    private readonly IPersistencePlanner _planner;
    private readonly PlanWriter _writer;
    private readonly IReadOnlyList<IScanAggregator> _aggregators;
    private readonly ILogger<PersistenceRunner> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="PersistenceRunner"/> class.
    /// </summary>
    /// <param name="planner">The planner.</param>
    /// <param name="writer">Writes the plans.</param>
    /// <param name="aggregators">The aggregators.</param>
    /// <param name="logger">The logger.</param>
    public PersistenceRunner(IPersistencePlanner planner, PlanWriter writer, IEnumerable<IScanAggregator> aggregators, ILogger<PersistenceRunner> logger)
    {
        _planner = planner;
        _writer = writer;
        _aggregators = aggregators.OrderBy(a => a.Order).ToList();
        _logger = logger;
    }

    /// <summary>
    /// Writes a subtree.
    /// </summary>
    /// <param name="input">The subtree.</param>
    /// <param name="request">The scan request.</param>
    /// <param name="scope">The cache of the scan.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The outcome.</returns>
    public async Task<PersistenceResult> RunAsync(PersistenceInput input, ScanRequest request, FileScanScope scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);

        PersistencePlan? plan = null;
        try
        {
            plan = await _planner.CreatePlanAsync(input, request, cancellationToken).ConfigureAwait(false);
            if (!plan.IsEmpty)
            {
                foreach (var aggregator in _aggregators)
                {
                    var operations = await aggregator.AggregateSubtreeAsync(plan, request, cancellationToken).ConfigureAwait(false);
                    plan = plan with { Operations = [.. plan.Operations, .. operations] };
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "Error planning {Container} in library {LibraryId}", input.SubtreeRoot, input.LibraryId);
            return new PersistenceResult
            {
                Plan = plan ?? new PersistencePlan { LibraryId = input.LibraryId, SubtreeRoot = input.SubtreeRoot },
                Error = ex
            };
        }

        return await _writer.WriteAsync(plan, scope, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes what can only be told at the end of a scan.
    /// </summary>
    /// <param name="result">The totals of the scan so far.</param>
    /// <param name="scope">The cache of the scan.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The outcomes.</returns>
    public async Task<IReadOnlyList<PersistenceResult>> CompleteAsync(ScanResult result, FileScanScope scope, CancellationToken cancellationToken)
    {
        var results = new List<PersistenceResult>();
        foreach (var aggregator in _aggregators)
        {
            try
            {
                // Each sees what the ones before it wrote.
                if (await aggregator.CompleteScanAsync(result, cancellationToken).ConfigureAwait(false) is { } plan)
                {
                    results.Add(await _writer.WriteAsync(plan, scope, cancellationToken).ConfigureAwait(false));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Error in {Aggregator}", aggregator.Name);
            }
        }

        return results;
    }
}
