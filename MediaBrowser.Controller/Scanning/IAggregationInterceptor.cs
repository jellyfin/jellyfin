using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Scanning.Model;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// Stage 2.5: sees each item that was built from a file, and each container such as a series or an album, before it gets its
/// metadata.
/// </summary>
/// <remarks>
/// The items are not stored yet, so the properties of <see cref="IdentifiedItem.Item"/> can be set directly. Metadata that is
/// found in the next stage can replace them. To change how a container is found, use an <see cref="IContainerResolver"/>.
/// <para>
/// It is not called for a refresh of stored items, because those do not go through this stage.
/// </para>
/// </remarks>
public interface IAggregationInterceptor : IScanInterceptor
{
    /// <summary>
    /// Sees an item.
    /// </summary>
    /// <param name="item">The item. <see cref="IdentifiedItem.IsContainer"/> tells whether it is a container.</param>
    /// <param name="context">The scan context.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The item to go on with. It must keep its ID and its containers.</returns>
    ValueTask<IdentifiedItem> InterceptAsync(IdentifiedItem item, ScanContext context, CancellationToken cancellationToken);
}
