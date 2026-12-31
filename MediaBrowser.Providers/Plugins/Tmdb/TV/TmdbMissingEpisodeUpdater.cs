using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace MediaBrowser.Providers.Plugins.Tmdb.TV;

/// <summary>
/// Runs the <see cref="TmdbMissingEpisodeProvider"/> for series that are stored. It adds and deletes items itself, so a library
/// scan does not run it with the other providers.
/// </summary>
internal sealed class TmdbMissingEpisodeUpdater
{
    private readonly IProviderManager _providerManager;
    private readonly ILibraryManager _libraryManager;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="TmdbMissingEpisodeUpdater"/> class.
    /// </summary>
    /// <param name="providerManager">The provider manager.</param>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="logger">The logger.</param>
    public TmdbMissingEpisodeUpdater(IProviderManager providerManager, ILibraryManager libraryManager, IFileSystem fileSystem, ILogger logger)
    {
        _providerManager = providerManager;
        _libraryManager = libraryManager;
        _fileSystem = fileSystem;
        _logger = logger;
    }

    /// <summary>
    /// Updates the virtual episodes of some series. An error in one does not affect the others.
    /// </summary>
    /// <param name="series">The series.</param>
    /// <param name="progress">The progress, from 0 to 100.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task.</returns>
    public async Task UpdateAsync(IReadOnlyList<Series> series, IProgress<double> progress, CancellationToken cancellationToken)
    {
        var options = new MetadataRefreshOptions(new DirectoryService(_fileSystem))
        {
            MetadataRefreshMode = MetadataRefreshMode.Default,
            ImageRefreshMode = MetadataRefreshMode.ValidationOnly,
            IsAutomated = true
        };

        for (var i = 0; i < series.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var item = series[i];
            try
            {
                // Only there if the library uses it.
                var provider = _providerManager
                    .GetMetadataProviders<Series>(item, _libraryManager.GetLibraryOptions(item))
                    .OfType<TmdbMissingEpisodeProvider>()
                    .FirstOrDefault();
                if (provider is not null && provider.HasChanged(item, options.DirectoryService))
                {
                    await provider.FetchAsync(item, options, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Error updating the missing episodes of {SeriesName}", item.Name);
            }

            progress.Report(100.0 * (i + 1) / series.Count);
        }
    }
}
