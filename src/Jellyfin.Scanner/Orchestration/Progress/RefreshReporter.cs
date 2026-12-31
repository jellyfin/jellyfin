using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Scanner.Orchestration.Pipeline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Orchestration.Progress;

/// <summary>
/// Passes the progress of a scan on to the provider manager, from where the dashboard shows it next to each library.
/// </summary>
internal sealed class RefreshReporter
{
    private readonly ILibraryManager _libraryManager;
    private readonly IProviderManager _providerManager;
    private readonly ScanLibraries _libraries;

    /// <summary>
    /// Initializes a new instance of the <see cref="RefreshReporter"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="providerManager">The provider manager.</param>
    /// <param name="libraries">The libraries.</param>
    public RefreshReporter(ILibraryManager libraryManager, IProviderManager providerManager, ScanLibraries libraries)
    {
        _libraryManager = libraryManager;
        _providerManager = providerManager;
        _libraries = libraries;
    }

    /// <summary>
    /// Reports that a scan starts.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>The items to report the rest of the scan for.</returns>
    public IReadOnlyList<BaseItem> Start(ScanRequest request)
    {
        // The progress of a library is that of its root folders. A scan of some changed files is over before anybody looks.
        IReadOnlyList<BaseItem> items = request.Mode switch
        {
            ScanMode.ScanPaths => [],
            ScanMode.EnrichMetadata or ScanMode.EnrichImages => Get<BaseItem>(request.ItemIds),
            _ => Get<CollectionFolder>(_libraries.GetIds(request)).SelectMany(l => l.GetPhysicalFolders()).DistinctBy(f => f.Id).ToList<BaseItem>()
        };
        foreach (var item in items)
        {
            _providerManager.OnRefreshStart(item);
        }

        return items;
    }

    /// <summary>
    /// Reports how far a scan is.
    /// </summary>
    /// <param name="items">The items.</param>
    /// <param name="percent">The progress from 0 to 100.</param>
    public void Report(IReadOnlyList<BaseItem> items, double percent)
    {
        foreach (var item in items)
        {
            _providerManager.OnRefreshProgress(item, percent);
        }
    }

    /// <summary>
    /// Reports that a scan has ended.
    /// </summary>
    /// <param name="items">The items.</param>
    public void Complete(IReadOnlyList<BaseItem> items)
    {
        foreach (var item in items)
        {
            _providerManager.OnRefreshComplete(item);
        }
    }

    private List<T> Get<T>(IEnumerable<Guid> ids) => ids.Select(id => _libraryManager.GetItemById(id)).OfType<T>().ToList();
}
