using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Scanning.Model;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// Stage 2.5: turns a <see cref="ContainerKey"/> into a <see cref="ContainerInfo"/>.
/// </summary>
/// <remarks>
/// The <see cref="FileScanScope"/> calls a resolver until it succeeds once per key and scan, and caches the result.
/// Any file of the container can be the one that triggers the call, so the result must not depend on which one it is.
/// If several resolvers handle the same kind, the one registered last is used, so a plugin can replace a built-in one.
/// A resolver first looks for an existing container in the database (read-only lookups only) and
/// otherwise builds a new detached carrier. It may read container-level sidecar files.
/// <para>
/// A resolver must not write to the database and must not start its own parallel work.
/// </para>
/// </remarks>
public interface IContainerResolver
{
    /// <summary>
    /// Gets the kind of container this resolver handles.
    /// </summary>
    ContainerKind Kind { get; }

    /// <summary>
    /// Resolves a container.
    /// </summary>
    /// <param name="key">The key to resolve. Its <see cref="ContainerKey.Kind"/> equals <see cref="Kind"/>.</param>
    /// <param name="source">A file that is in the container, with the container keys in its best candidate.</param>
    /// <param name="context">The scan context. Parent containers are resolved through its <see cref="ScanContext.Scope"/>.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The resolved container.</returns>
    ValueTask<ContainerInfo> ResolveAsync(ContainerKey key, IdentificationResult source, ScanContext context, CancellationToken cancellationToken);
}
