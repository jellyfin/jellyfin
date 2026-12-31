using System;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Aggregation;

/// <summary>
/// Creates the scope for a scan.
/// </summary>
internal sealed class FileScanScopeFactory
{
    private readonly Dictionary<ContainerKind, IContainerResolver> _resolvers;

    /// <summary>
    /// Initializes a new instance of the <see cref="FileScanScopeFactory"/> class.
    /// </summary>
    /// <param name="resolvers">The container resolvers. The last one of a kind is used.</param>
    public FileScanScopeFactory(IEnumerable<IContainerResolver> resolvers)
    {
        _resolvers = resolvers.GroupBy(r => r.Kind).ToDictionary(g => g.Key, g => g.Last());
    }

    /// <summary>
    /// Creates a scope. The caller disposes it when the scan ends.
    /// </summary>
    /// <param name="correlationId">The correlation ID of the scan.</param>
    /// <returns>The scope.</returns>
    public FileScanScope Create(Guid correlationId) => new DefaultFileScanScope(correlationId, _resolvers);
}
