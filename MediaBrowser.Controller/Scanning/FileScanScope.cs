using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Scanning.Model;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// Stage 2.5: the cache that lives for exactly one scan.
/// </summary>
/// <remarks>
/// The scope resolves each <see cref="ContainerKey"/> once. Callers that ask for the same key at the same
/// time all wait for that single resolution; callers for different keys never block each other. Memory is
/// bounded by the number of distinct containers, not by the number of files. A resolution that fails is not
/// remembered, so the next caller tries again.
/// <para>
/// The scope also records every <see cref="IdentificationResult"/> by container, so later stages can tell
/// when a container subtree is complete. It holds no database connection and is disposed by the
/// orchestrator when the scan ends.
/// </para>
/// <para>
/// Stage 3 leaves enriched items here for the container they are in, because the database does not have them until Stage 4.
/// </para>
/// </remarks>
public abstract class FileScanScope : IAsyncDisposable
{
    /// <summary>
    /// Gets the correlation ID of the scan that owns this scope.
    /// </summary>
    public abstract Guid CorrelationId { get; }

    /// <summary>
    /// Gets a container, resolving it with the registered <see cref="IContainerResolver"/> for its kind on first use.
    /// </summary>
    /// <param name="key">The container key.</param>
    /// <param name="source">The identified file that is in the container. Its best candidate has to list <paramref name="key"/>
    /// among its containers. A classifier can pass the result it is about to return.</param>
    /// <param name="context">The scan context.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The resolved container.</returns>
    public abstract ValueTask<ContainerInfo> GetOrAddContainerAsync(
        ContainerKey key,
        IdentificationResult source,
        ScanContext context,
        CancellationToken cancellationToken);

    /// <summary>
    /// Gets a container, resolving it with <paramref name="factory"/> on first use.
    /// </summary>
    /// <param name="key">The container key.</param>
    /// <param name="factory">The function that resolves the container. Not called again for a key once it has succeeded.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The resolved container.</returns>
    public abstract ValueTask<ContainerInfo> GetOrAddContainerAsync(
        ContainerKey key,
        Func<ContainerKey, CancellationToken, ValueTask<ContainerInfo>> factory,
        CancellationToken cancellationToken);

    /// <summary>
    /// Gets a container that has already been resolved, without resolving it.
    /// </summary>
    /// <param name="key">The container key.</param>
    /// <param name="container">The container, if it has been resolved.</param>
    /// <returns><c>true</c> if the container has been resolved.</returns>
    public abstract bool TryGetContainer(ContainerKey key, [NotNullWhen(true)] out ContainerInfo? container);

    /// <summary>
    /// Gets every container resolved so far.
    /// </summary>
    /// <returns>The resolved containers.</returns>
    public abstract IReadOnlyCollection<ContainerInfo> GetContainers();

    /// <summary>
    /// Records an identified file under every container of its best candidate. A result without candidates is not recorded.
    /// </summary>
    /// <param name="result">The identification result.</param>
    public abstract void AddItem(IdentificationResult result);

    /// <summary>
    /// Gets the identified files recorded under a container.
    /// </summary>
    /// <param name="key">The container key.</param>
    /// <returns>The identified files, in the order they were added.</returns>
    public abstract IReadOnlyList<IdentificationResult> GetItems(ContainerKey key);

    /// <summary>
    /// Gets every identified file recorded in this scope.
    /// </summary>
    /// <returns>The identified files.</returns>
    public abstract IReadOnlyCollection<IdentificationResult> GetAllItems();

    /// <summary>
    /// Records an enriched item for the container that is its parent. An item whose parent is not a container of this scan,
    /// or has been enriched already, is not recorded. If the item changed, that is recorded for every container it lies in.
    /// </summary>
    /// <param name="item">The enriched item.</param>
    public abstract void AddEnrichedItem(EnrichedItem item);

    /// <summary>
    /// Gets the enriched items whose parent is a container, and stops recording them.
    /// </summary>
    /// <param name="containerId">The ID of the item of the container.</param>
    /// <returns>The items.</returns>
    public abstract IReadOnlyList<BaseItem> TakeEnrichedChildren(Guid containerId);

    /// <summary>
    /// Checks whether something in a container, at any depth, was enriched in this scan and got other metadata.
    /// </summary>
    /// <param name="containerId">The ID of the item of the container.</param>
    /// <returns><c>true</c> if something in it is new or changed.</returns>
    public abstract bool HasChangedContent(Guid containerId);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await DisposeAsyncCore().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Releases the cached data.
    /// </summary>
    /// <returns>A task that completes when the scope is released.</returns>
    protected virtual ValueTask DisposeAsyncCore() => ValueTask.CompletedTask;
}
