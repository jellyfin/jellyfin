using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Plugins.Tmdb.TV;

/// <summary>
/// Adds upcoming and missing episodes after a library scan, for the libraries that want them. It runs once for all series,
/// when the files of all new episodes are known.
/// </summary>
/// <remarks>
/// The provider stores the seasons and episodes itself, because the scheduled task uses it without a scan. So there is nothing
/// to return.
/// </remarks>
public class TmdbMissingEpisodeAggregator : IScanAggregator
{
    private readonly ILibraryManager _libraryManager;
    private readonly IProviderManager _providerManager;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger<TmdbMissingEpisodeAggregator> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="TmdbMissingEpisodeAggregator"/> class.
    /// </summary>
    /// <param name="libraryManager">The <see cref="ILibraryManager"/>.</param>
    /// <param name="providerManager">The <see cref="IProviderManager"/>.</param>
    /// <param name="fileSystem">The <see cref="IFileSystem"/>.</param>
    /// <param name="logger">The <see cref="ILogger{TmdbMissingEpisodeAggregator}"/>.</param>
    public TmdbMissingEpisodeAggregator(
        ILibraryManager libraryManager,
        IProviderManager providerManager,
        IFileSystem fileSystem,
        ILogger<TmdbMissingEpisodeAggregator> logger)
    {
        _libraryManager = libraryManager;
        _providerManager = providerManager;
        _fileSystem = fileSystem;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "TMDb missing episodes";

    /// <inheritdoc />
    public int Order => 40;

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PersistenceOperation>> AggregateSubtreeAsync(PersistencePlan plan, ScanRequest request, CancellationToken cancellationToken)
        => ValueTask.FromResult<IReadOnlyList<PersistenceOperation>>([]);

    /// <inheritdoc />
    public async ValueTask<PersistencePlan?> CompleteScanAsync(ScanResult result, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);

        // Virtual episodes of libraries that no longer want them are deleted by the scheduled task.
        var configuration = Plugin.Instance?.Configuration;
        if (result.Request.Mode is not (ScanMode.ScanAll or ScanMode.ScanChanged)
            || configuration is null
            || (!configuration.ImportUnairedEpisodes && !configuration.ImportMissingEpisodes)
            || configuration.EnabledMissingEpisodeLibraries.Length == 0)
        {
            return null;
        }

        var enabledIds = configuration.EnabledMissingEpisodeLibraries.Select(Guid.Parse).ToHashSet();
        var series = _libraryManager
            .GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.Series], Recursive = true })
            .OfType<Series>()
            .Where(s => s.HasProviderId(MetadataProvider.Tmdb) && _libraryManager.GetCollectionFolders(s).Any(f => enabledIds.Contains(f.Id)))
            .ToList();
        await new TmdbMissingEpisodeUpdater(_providerManager, _libraryManager, _fileSystem, _logger)
            .UpdateAsync(series, new Progress<double>(), cancellationToken)
            .ConfigureAwait(false);
        return null;
    }
}
