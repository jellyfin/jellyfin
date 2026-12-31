using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Providers.MediaInfo;

namespace Jellyfin.Scanner.Enrichment.Probe;

/// <summary>
/// Takes the place of the <see cref="ProbeProvider"/> among the providers of an item, to collect what it finds instead of
/// storing it.
/// </summary>
/// <typeparam name="T">The type of the item.</typeparam>
internal sealed class ScanProbe<T> : ICustomMetadataProvider<T>, IPreRefreshProvider, IForcedProvider, IHasItemChangeMonitor, IHasOrder
    where T : BaseItem
{
    private readonly ProbeProvider _provider;
    private readonly MediaProbe _probe;

    /// <summary>
    /// Initializes a new instance of the <see cref="ScanProbe{T}"/> class.
    /// </summary>
    /// <param name="provider">The provider.</param>
    /// <param name="probe">Receives the results.</param>
    public ScanProbe(ProbeProvider provider, MediaProbe probe)
    {
        _provider = provider;
        _probe = probe;
    }

    /// <inheritdoc />
    public string Name => _provider.Name;

    /// <inheritdoc />
    public int Order => _provider.Order;

    /// <summary>
    /// Reports that the file has to be probed. An instance only exists if that is the case.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="directoryService">The directory service.</param>
    /// <returns><c>true</c>.</returns>
    public bool HasChanged(BaseItem item, IDirectoryService directoryService) => true;

    /// <inheritdoc />
    public Task<ItemUpdateType> FetchAsync(T item, MetadataRefreshOptions options, CancellationToken cancellationToken)
        => _provider.ProbeAsync(item, options, _probe, cancellationToken);
}
