using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Aggregation;

/// <summary>
/// The cache of a running scan.
/// </summary>
internal sealed class DefaultFileScanScope : FileScanScope
{
    /// <summary>
    /// How many bytes of file contents are kept. Stage 2 goes through a whole library before Stage 3 starts, so without a limit they would
    /// pile up. This is enough for the tags of several thousand songs. Other files are opened again.
    /// </summary>
    internal const long MaxContentSize = 32 * 1024 * 1024;

    private readonly ConcurrentDictionary<ContainerKey, Task<ContainerInfo>> _resolutions = new();
    private readonly ConcurrentDictionary<ContainerKey, ContainerInfo> _resolvedContainers = new();

    // By the ID of the parent. Null once the parent has taken them, so that the rest does not stay in memory for nothing.
    private readonly ConcurrentDictionary<Guid, ConcurrentQueue<BaseItem>?> _enrichedChildren = new();
    private readonly ConcurrentDictionary<Guid, BaseItem> _items = new();
    private readonly ConcurrentDictionary<Guid, bool> _withChangedContent = new();
    private readonly ConcurrentDictionary<string, FileContent> _contents = new(StringComparer.Ordinal);
    private readonly IReadOnlyDictionary<ContainerKind, IContainerResolver> _resolvers;
    private long _contentSize;
    private volatile bool _isDisposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="DefaultFileScanScope"/> class.
    /// </summary>
    /// <param name="correlationId">The correlation ID of the scan.</param>
    /// <param name="resolvers">The container resolvers.</param>
    public DefaultFileScanScope(Guid correlationId, IReadOnlyDictionary<ContainerKind, IContainerResolver> resolvers)
    {
        CorrelationId = correlationId;
        _resolvers = resolvers;
    }

    /// <inheritdoc />
    public override Guid CorrelationId { get; }

    /// <summary>
    /// Gets about how many bytes the contents of files take.
    /// </summary>
    internal long ContentSize => Interlocked.Read(ref _contentSize);

    /// <inheritdoc />
    public override ValueTask<ContainerInfo> GetOrAddContainerAsync(
        ContainerKey key,
        IdentificationResult source,
        ScanContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(context);

        return _resolvers.TryGetValue(key.Kind, out var resolver)
            ? GetOrAddContainerAsync(key, (k, ct) => resolver.ResolveAsync(k, source, context, ct), cancellationToken)
            : throw new InvalidOperationException($"There is no container resolver for {key.Kind}.");
    }

    /// <inheritdoc />
    public override async ValueTask<ContainerInfo> GetOrAddContainerAsync(
        ContainerKey key,
        Func<ContainerKey, CancellationToken, ValueTask<ContainerInfo>> factory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(factory);

        while (true)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            cancellationToken.ThrowIfCancellationRequested();

            if (!_resolutions.TryGetValue(key, out var resolution))
            {
                var ownResolution = new TaskCompletionSource<ContainerInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
                resolution = _resolutions.GetOrAdd(key, ownResolution.Task);
                if (resolution == ownResolution.Task)
                {
                    return await ResolveAsync(key, factory, ownResolution, cancellationToken).ConfigureAwait(false);
                }
            }

            try
            {
                return await resolution.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Only the caller that was resolving the container gave up, so somebody else has to do it.
            }
        }
    }

    /// <inheritdoc />
    public override bool TryGetContainer(ContainerKey key, [NotNullWhen(true)] out ContainerInfo? container)
        => _resolvedContainers.TryGetValue(key, out container);

    /// <inheritdoc />
    public override IReadOnlyCollection<ContainerInfo> GetContainers()
        => [.. _resolvedContainers.Values];

    /// <inheritdoc />
    public override void AddEnrichedItem(EnrichedItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        ObjectDisposedException.ThrowIf(_isDisposed, this);

        var parentId = item.Item.ParentId;
        if (item.Source.Containers.Any(c => c.Item.Id.Equals(parentId)))
        {
            _enrichedChildren.GetOrAdd(parentId, _ => new ConcurrentQueue<BaseItem>())?.Enqueue(item.Item);
        }

        if (item.MetadataChanged)
        {
            foreach (var container in item.Source.Containers)
            {
                _withChangedContent[container.Item.Id] = true;
            }
        }
    }

    /// <inheritdoc />
    public override IReadOnlyList<BaseItem> TakeEnrichedChildren(Guid containerId)
    {
        _enrichedChildren.TryGetValue(containerId, out var children);
        _enrichedChildren[containerId] = null;
        return children?.ToArray() ?? [];
    }

    /// <inheritdoc />
    public override void AddItems(IEnumerable<BaseItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        ObjectDisposedException.ThrowIf(_isDisposed, this);

        foreach (var item in items)
        {
            _items[item.Id] = item;
        }
    }

    /// <inheritdoc />
    public override void ReleaseItems(IEnumerable<Guid> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);

        foreach (var id in ids)
        {
            _items.TryRemove(id, out _);
        }
    }

    /// <inheritdoc />
    public override BaseItem? FindItem(Guid id) => _items.GetValueOrDefault(id);

    /// <inheritdoc />
    public override void AddContent(FileContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        ObjectDisposedException.ThrowIf(_isDisposed, this);

        if (Interlocked.Add(ref _contentSize, content.Size) > MaxContentSize || !_contents.TryAdd(content.Path, content))
        {
            Interlocked.Add(ref _contentSize, -content.Size);
        }
    }

    /// <inheritdoc />
    public override FileContent? FindContent(string path) => _contents.GetValueOrDefault(path);

    /// <inheritdoc />
    public override T? TakeContent<T>(string path)
        where T : class
    {
        if (!_contents.TryRemove(path, out var content))
        {
            return null;
        }

        Interlocked.Add(ref _contentSize, -content.Size);
        return content.Value as T;
    }

    /// <inheritdoc />
    public override void ReleaseContents(Guid libraryId)
    {
        foreach (var content in _contents.Values.Where(c => c.LibraryId.Equals(libraryId)))
        {
            TakeContent<object>(content.Path);
        }
    }

    /// <inheritdoc />
    public override bool HasChangedContent(Guid containerId) => _withChangedContent.ContainsKey(containerId);

    /// <inheritdoc />
    protected override ValueTask DisposeAsyncCore()
    {
        _isDisposed = true;
        _resolutions.Clear();
        _resolvedContainers.Clear();
        _enrichedChildren.Clear();
        _items.Clear();
        _withChangedContent.Clear();
        _contents.Clear();
        return base.DisposeAsyncCore();
    }

    private async ValueTask<ContainerInfo> ResolveAsync(
        ContainerKey key,
        Func<ContainerKey, CancellationToken, ValueTask<ContainerInfo>> factory,
        TaskCompletionSource<ContainerInfo> resolution,
        CancellationToken cancellationToken)
    {
        try
        {
            var container = await factory(key, cancellationToken).ConfigureAwait(false);
            _resolvedContainers[key] = container;
            resolution.SetResult(container);
            return container;
        }
        catch (Exception ex)
        {
            _resolutions.TryRemove(KeyValuePair.Create(key, resolution.Task));
            if (ex is OperationCanceledException)
            {
                resolution.SetCanceled(CancellationToken.None);
            }
            else
            {
                resolution.SetException(ex);

                // Often nobody else is waiting, and the caller gets the exception anyway.
                _ = resolution.Task.Exception;
            }

            throw;
        }
    }
}
