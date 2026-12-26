using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning.Model;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// Stage 2.5: the cache that lives for exactly one scan.
/// </summary>
/// <remarks>
/// The scope resolves each <see cref="ContainerKey"/> once. Callers that ask for the same key at the same
/// time all wait for that single resolution; callers for different keys never block each other. Memory is
/// bounded by the number of distinct containers, not by the number of files, and there is a limit for the content of files. A resolution
/// that fails is not remembered, so the next caller tries again.
/// <para>
/// It holds no database connection and is disposed by the orchestrator when the scan ends.
/// </para>
/// <para>
/// Stage 3 leaves enriched items here for the container they are in, because the database does not have them until Stage 4.
/// They stay until the container takes them.
/// </para>
/// <para>
/// Stage 2 leaves here what it has read from files that Stage 3 needs as well, such as the tags of a song. There is not always room for it,
/// so it can only save opening a file again.
/// </para>
/// <para>
/// Entities and plugins look up others by ID with the <see cref="ILibraryManager"/>, such as an episode its series. While a stage calls them,
/// it connects the library manager with this cache. Only what the stage calls is connected: the rest of the server does not see items that
/// are not saved.
/// </para>
/// </remarks>
public abstract class FileScanScope : IAsyncDisposable
{
    // this is not supposed to be the permanent solution to the issue of the librarymanagers cache and the Scan cache scope diverging.
    // in the future the scanner should be fully selfcontained and not rely on other parts of the code so it can rely on its own cache to be the single source of truth.
    private static readonly AsyncLocal<Connection?> _current = new();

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
    /// Finds an item in the scope that the caller is connected with.
    /// </summary>
    /// <param name="id">The ID.</param>
    /// <returns>The item, or <c>null</c> if there is none, or if the caller does not belong to a scan.</returns>
    public static BaseItem? FindInCurrent(Guid id)
    {
        for (var connection = _current.Value; connection is not null; connection = connection.Outer)
        {
            if (connection.Scope?.FindItem(id) is { } item)
            {
                return item;
            }
        }

        return null;
    }

    /// <summary>
    /// Lets the library manager find the items of this scope for the caller and everything it calls, until the result is disposed.
    /// </summary>
    /// <returns>Ends it. What was started in the meantime and still runs is not connected any more either.</returns>
    public IDisposable Connect() => _current.Value = new Connection(this, _current.Value);

    /// <summary>
    /// Adds items that have to be found by ID. An item with the same ID is replaced.
    /// </summary>
    /// <param name="items">The items.</param>
    public abstract void AddItems(IEnumerable<BaseItem> items);

    /// <summary>
    /// Takes out items that nothing needs any more, because they are saved. From then on they are what the database says, which others can
    /// change.
    /// </summary>
    /// <param name="ids">The IDs of the items.</param>
    public abstract void ReleaseItems(IEnumerable<Guid> ids);

    /// <summary>
    /// Finds an item that was added.
    /// </summary>
    /// <param name="id">The ID.</param>
    /// <returns>The item, or <c>null</c> if there is none.</returns>
    public abstract BaseItem? FindItem(Guid id);

    /// <summary>
    /// Takes what was read from a file out of the scope that the caller is connected with.
    /// </summary>
    /// <param name="path">The path of the file.</param>
    /// <typeparam name="T">The type of the content.</typeparam>
    /// <returns>The content, or <c>null</c> if the caller has to open the file.</returns>
    public static T? TakeContentFromCurrent<T>(string path)
        where T : class
        => _current.Value?.Scope?.TakeContent<T>(path);

    /// <summary>
    /// Tells the scope that the caller is connected with how old a file is now. If somebody has changed it since it was read, what was read
    /// is dropped.
    /// </summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="lastModifiedUtc">When the file was changed last, in UTC.</param>
    public static void CheckContentOfCurrent(string path, DateTime lastModifiedUtc)
    {
        if (_current.Value?.Scope is { } scope && scope.FindContent(path) is { } content && content.LastModifiedUtc != lastModifiedUtc)
        {
            scope.TakeContent<object>(path);
        }
    }

    /// <summary>
    /// Keeps what was read from a file, if there is room for it.
    /// </summary>
    /// <param name="content">The content.</param>
    public abstract void AddContent(FileContent content);

    /// <summary>
    /// Finds what was read from a file, and leaves it for others.
    /// </summary>
    /// <param name="path">The path of the file.</param>
    /// <returns>The content, or <c>null</c> if there is none.</returns>
    public abstract FileContent? FindContent(string path);

    /// <summary>
    /// Takes out what was read from a file, because nobody else needs it.
    /// </summary>
    /// <param name="path">The path of the file.</param>
    /// <typeparam name="T">The type of the content.</typeparam>
    /// <returns>The content, or <c>null</c> if there is none of this type.</returns>
    public abstract T? TakeContent<T>(string path)
        where T : class;

    /// <summary>
    /// Takes out everything that was read from the files of a library.
    /// </summary>
    /// <param name="libraryId">The ID of the library.</param>
    public abstract void ReleaseContents(Guid libraryId);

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

    private sealed class Connection(FileScanScope scope, Connection? outer) : IDisposable
    {
        // Everything that was started in the meantime has this object, so it is not enough to take it out of the current context.
        private volatile FileScanScope? _scope = scope;

        public FileScanScope? Scope => _scope;

        public Connection? Outer { get; } = outer;

        public void Dispose()
        {
            _scope = null;
            if (ReferenceEquals(_current.Value, this))
            {
                _current.Value = Outer;
            }
        }
    }
}
