#pragma warning disable CS0618 // Runs once for all series after a scan, so that the files of a new episode are known.

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Plugins.Tmdb.TV;

/// <summary>
/// Adds upcoming and missing episodes after a library scan, for the libraries that want them.
/// </summary>
public class TmdbMissingEpisodesPostScanTask : ILibraryPostScanTask
{
    private readonly ILibraryManager _libraryManager;
    private readonly IProviderManager _providerManager;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger<TmdbMissingEpisodesPostScanTask> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="TmdbMissingEpisodesPostScanTask"/> class.
    /// </summary>
    /// <param name="libraryManager">The <see cref="ILibraryManager"/>.</param>
    /// <param name="providerManager">The <see cref="IProviderManager"/>.</param>
    /// <param name="fileSystem">The <see cref="IFileSystem"/>.</param>
    /// <param name="logger">The <see cref="ILogger{TmdbMissingEpisodesPostScanTask}"/>.</param>
    public TmdbMissingEpisodesPostScanTask(
        ILibraryManager libraryManager,
        IProviderManager providerManager,
        IFileSystem fileSystem,
        ILogger<TmdbMissingEpisodesPostScanTask> logger)
    {
        _libraryManager = libraryManager;
        _providerManager = providerManager;
        _fileSystem = fileSystem;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task Run(IProgress<double> progress, CancellationToken cancellationToken)
    {
        // Virtual episodes of libraries that no longer want them are deleted by the scheduled task.
        var configuration = Plugin.Instance?.Configuration;
        if (configuration is null
            || (!configuration.ImportUnairedEpisodes && !configuration.ImportMissingEpisodes)
            || configuration.EnabledMissingEpisodeLibraries.Length == 0)
        {
            return;
        }

        var enabledIds = configuration.EnabledMissingEpisodeLibraries.Select(Guid.Parse).ToHashSet();
        var series = _libraryManager
            .GetItemList(new InternalItemsQuery { IncludeItemTypes = [BaseItemKind.Series], Recursive = true })
            .OfType<Series>()
            .Where(s => s.HasProviderId(MetadataProvider.Tmdb) && _libraryManager.GetCollectionFolders(s).Any(f => enabledIds.Contains(f.Id)))
            .ToList();
        await new TmdbMissingEpisodeUpdater(_providerManager, _libraryManager, _fileSystem, _logger)
            .UpdateAsync(series, progress, cancellationToken)
            .ConfigureAwait(false);
    }
}
