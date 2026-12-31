using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;

namespace MediaBrowser.Controller.Scanning;

/// <summary>
/// Refreshes the metadata and images of one item right away and stores the result.
/// </summary>
/// <remarks>
/// This is for items that are not made from files, such as views, channels and the libraries themselves, and for callers that
/// cannot wait behind a scan. Everything else goes through <see cref="ILibraryScanner"/>.
/// </remarks>
public interface IItemRefresher
{
    /// <summary>
    /// Refreshes an item, but nothing that is in it.
    /// </summary>
    /// <param name="item">The item. This instance is updated.</param>
    /// <param name="options">The options.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>What changed.</returns>
    Task<ItemUpdateType> RefreshAsync(BaseItem item, MetadataRefreshOptions options, CancellationToken cancellationToken);
}
