using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Providers;
using MediaBrowser.Providers.Manager;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Enrichment.Images;

/// <summary>
/// Decides which images an item needs, and waits until the limit of an online provider allows it to ask for them. The provider manager
/// looks for the provider by its name, so a <see cref="LimitedImageProvider"/> only covers the downloads.
/// </summary>
internal sealed class LimitedItemImageProvider : ItemImageProvider
{
    private readonly ProviderThrottle _throttle;

    /// <summary>
    /// Initializes a new instance of the <see cref="LimitedItemImageProvider"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="providerManager">The provider manager.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="throttle">The limits.</param>
    public LimitedItemImageProvider(ILogger logger, IProviderManager providerManager, IFileSystem fileSystem, ProviderThrottle throttle)
        : base(logger, providerManager, fileSystem)
    {
        _throttle = throttle;
    }

    /// <inheritdoc />
    protected override Task<IEnumerable<RemoteImageInfo>> GetAvailableImagesAsync(BaseItem item, IRemoteImageProvider provider, CancellationToken cancellationToken)
        => _throttle.RunAsync(provider.Name, () => base.GetAvailableImagesAsync(item, provider, cancellationToken), cancellationToken);
}
