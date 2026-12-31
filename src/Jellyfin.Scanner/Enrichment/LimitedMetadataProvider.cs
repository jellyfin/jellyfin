using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Providers;

namespace Jellyfin.Scanner.Enrichment;

/// <summary>
/// An online metadata provider that waits until its limit allows the next call.
/// </summary>
/// <typeparam name="TItem">The type of the item.</typeparam>
/// <typeparam name="TLookup">The type of the lookup info.</typeparam>
internal sealed class LimitedMetadataProvider<TItem, TLookup> : IRemoteMetadataProvider<TItem, TLookup>
    where TItem : BaseItem, IHasLookupInfo<TLookup>
    where TLookup : ItemLookupInfo, new()
{
    private readonly IRemoteMetadataProvider<TItem, TLookup> _provider;
    private readonly ProviderThrottle _throttle;

    /// <summary>
    /// Initializes a new instance of the <see cref="LimitedMetadataProvider{TItem, TLookup}"/> class.
    /// </summary>
    /// <param name="provider">The provider.</param>
    /// <param name="throttle">The limits.</param>
    public LimitedMetadataProvider(IRemoteMetadataProvider<TItem, TLookup> provider, ProviderThrottle throttle)
    {
        _provider = provider;
        _throttle = throttle;
    }

    /// <inheritdoc />
    public string Name => _provider.Name;

    /// <inheritdoc />
    public Task<MetadataResult<TItem>> GetMetadata(TLookup info, CancellationToken cancellationToken)
        => _throttle.RunAsync(Name, () => _provider.GetMetadata(info, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<IEnumerable<RemoteSearchResult>> GetSearchResults(TLookup searchInfo, CancellationToken cancellationToken)
        => _throttle.RunAsync(Name, () => _provider.GetSearchResults(searchInfo, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
        => _throttle.RunAsync(Name, () => _provider.GetImageResponse(url, cancellationToken), cancellationToken);
}
