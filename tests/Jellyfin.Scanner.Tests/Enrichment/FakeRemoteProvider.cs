using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Providers;

namespace Jellyfin.Scanner.Tests.Enrichment;

/// <summary>
/// Stands in for an online provider, such as one of a plugin.
/// </summary>
/// <typeparam name="T">The type of the item.</typeparam>
/// <typeparam name="TLookup">The type of the lookup info.</typeparam>
/// <param name="name">The name of the provider.</param>
/// <param name="getMetadata">Creates the metadata, or returns <c>null</c> if there is none.</param>
internal sealed class FakeRemoteProvider<T, TLookup>(string name, Func<TLookup, MetadataResult<T>?> getMetadata) : IRemoteMetadataProvider<T, TLookup>
    where T : BaseItem, IHasLookupInfo<TLookup>
    where TLookup : ItemLookupInfo, new()
{
    public string Name => name;

    public List<TLookup> Lookups { get; } = [];

    public List<TLookup> Searches { get; } = [];

    public IReadOnlyList<RemoteSearchResult> SearchResults { get; set; } = [];

    /// <summary>
    /// Gets or sets what a search finds, if that depends on what is asked. Otherwise it is <see cref="SearchResults"/>.
    /// </summary>
    public Func<TLookup, IReadOnlyList<RemoteSearchResult>>? Search { get; set; }

    public Task<MetadataResult<T>> GetMetadata(TLookup info, CancellationToken cancellationToken)
    {
        Lookups.Add(info);
        return Task.FromResult(getMetadata(info) ?? new MetadataResult<T>());
    }

    public Task<IEnumerable<RemoteSearchResult>> GetSearchResults(TLookup searchInfo, CancellationToken cancellationToken)
    {
        Searches.Add(searchInfo);
        return Task.FromResult((Search?.Invoke(searchInfo) ?? SearchResults).AsEnumerable());
    }

    public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken) => throw new NotSupportedException();
}
