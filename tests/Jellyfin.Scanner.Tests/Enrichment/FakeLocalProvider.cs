using System;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;

namespace Jellyfin.Scanner.Tests.Enrichment;

/// <summary>
/// Stands in for an NFO reader.
/// </summary>
/// <typeparam name="T">The type of the item.</typeparam>
/// <param name="name">The name of the provider.</param>
/// <param name="getMetadata">Creates the metadata, or returns <c>null</c> if there is no file.</param>
internal sealed class FakeLocalProvider<T>(string name, Func<ItemInfo, MetadataResult<T>?> getMetadata) : ILocalMetadataProvider<T>, IHasItemChangeMonitor
    where T : BaseItem
{
    public string Name => name;

    public bool IsChanged { get; set; }

    public int Calls { get; private set; }

    public bool HasChanged(BaseItem item, IDirectoryService directoryService) => IsChanged;

    public Task<MetadataResult<T>> GetMetadata(ItemInfo info, IDirectoryService directoryService, CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult(getMetadata(info) ?? new MetadataResult<T>());
    }
}
