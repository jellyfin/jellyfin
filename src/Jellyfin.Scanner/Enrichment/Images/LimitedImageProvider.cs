using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;

namespace Jellyfin.Scanner.Enrichment.Images;

/// <summary>
/// An online image provider that waits until its limit allows the next call.
/// </summary>
internal sealed class LimitedImageProvider : IRemoteImageProvider
{
    private readonly IRemoteImageProvider _provider;
    private readonly ProviderThrottle _throttle;

    /// <summary>
    /// Initializes a new instance of the <see cref="LimitedImageProvider"/> class.
    /// </summary>
    /// <param name="provider">The provider.</param>
    /// <param name="throttle">The limits.</param>
    public LimitedImageProvider(IRemoteImageProvider provider, ProviderThrottle throttle)
    {
        _provider = provider;
        _throttle = throttle;
    }

    /// <inheritdoc />
    public string Name => _provider.Name;

    /// <inheritdoc />
    public bool Supports(BaseItem item) => _provider.Supports(item);

    /// <inheritdoc />
    public IEnumerable<ImageType> GetSupportedImages(BaseItem item) => _provider.GetSupportedImages(item);

    /// <inheritdoc />
    public Task<IEnumerable<RemoteImageInfo>> GetImages(BaseItem item, CancellationToken cancellationToken)
        => _throttle.RunAsync(Name, () => _provider.GetImages(item, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
        => _throttle.RunAsync(Name, () => _provider.GetImageResponse(url, cancellationToken), cancellationToken);
}
