using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Tests.Persistence;

/// <summary>
/// Writes down what Stage 4 does.
/// </summary>
internal sealed class RecordingExecutor : IPersistenceExecutor, IScanAggregator
{
    private readonly ConcurrentQueue<PersistenceResult> _results = new();

    public IPersistenceExecutor? Executor { get; set; }

    /// <summary>
    /// Gets or sets something to do after each write, before the scan goes on.
    /// </summary>
    public Action<PersistenceResult>? Executed { get; set; }

    public IReadOnlyList<PersistenceResult> Results => [.. _results];

    /// <summary>
    /// Gets the number of results when all items were written, or <c>null</c> if the scan did not get that far.
    /// </summary>
    public int? EndOfItems { get; private set; }

    public string Name => "Recorder";

    public int Order => int.MinValue;

    public void Clear()
    {
        _results.Clear();
        EndOfItems = null;
    }

    public async ValueTask<PersistenceResult> ExecuteAsync(PersistencePlan plan, CancellationToken cancellationToken)
    {
        var result = await Executor!.ExecuteAsync(plan, cancellationToken);
        _results.Enqueue(result);
        Executed?.Invoke(result);
        return result;
    }

    public ValueTask<IReadOnlyList<PersistenceOperation>> AggregateSubtreeAsync(PersistencePlan plan, ScanRequest request, CancellationToken cancellationToken)
        => ValueTask.FromResult<IReadOnlyList<PersistenceOperation>>([]);

    public ValueTask<PersistencePlan?> CompleteScanAsync(ScanResult result, CancellationToken cancellationToken)
    {
        EndOfItems = _results.Count;
        return ValueTask.FromResult<PersistencePlan?>(null);
    }
}
