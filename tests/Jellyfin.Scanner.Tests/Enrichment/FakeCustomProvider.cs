using System;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;

namespace Jellyfin.Scanner.Tests.Enrichment;

/// <summary>
/// A provider that changes the item itself.
/// </summary>
/// <typeparam name="T">The type of the item.</typeparam>
/// <param name="name">The name of the provider.</param>
/// <param name="fetch">Changes the item.</param>
internal sealed class FakeCustomProvider<T>(string name, Func<T, ItemUpdateType> fetch) : ICustomMetadataProvider<T>
    where T : BaseItem
{
    public string Name => name;

    public Task<ItemUpdateType> FetchAsync(T item, MetadataRefreshOptions options, CancellationToken cancellationToken) => Task.FromResult(fetch(item));
}
