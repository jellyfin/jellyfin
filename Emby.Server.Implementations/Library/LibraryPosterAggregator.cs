using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace Emby.Server.Implementations.Library;

/// <summary>
/// Makes sure that libraries have a poster after a scan. It is made from the images of what is in the library, so there is
/// none as long as the library is empty.
/// </summary>
public class LibraryPosterAggregator : IScanAggregator
{
    private readonly ILibraryManager _libraryManager;
    private readonly IProviderManager _providerManager;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger<LibraryPosterAggregator> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="LibraryPosterAggregator"/> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="providerManager">The provider manager.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="logger">The logger.</param>
    public LibraryPosterAggregator(
        ILibraryManager libraryManager,
        IProviderManager providerManager,
        IFileSystem fileSystem,
        ILogger<LibraryPosterAggregator> logger)
    {
        _libraryManager = libraryManager;
        _providerManager = providerManager;
        _fileSystem = fileSystem;
        _logger = logger;
    }

    /// <inheritdoc />
    public string Name => "Library posters";

    /// <inheritdoc />
    public int Order => 30;

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PersistenceOperation>> AggregateSubtreeAsync(PersistencePlan plan, ScanRequest request, CancellationToken cancellationToken)
        => ValueTask.FromResult<IReadOnlyList<PersistenceOperation>>([]);

    /// <inheritdoc />
    public async ValueTask<PersistencePlan?> CompleteScanAsync(ScanResult result, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (result.Request.Mode is not (ScanMode.ScanAll or ScanMode.ScanChanged))
        {
            return null;
        }

        foreach (var library in _libraryManager.GetUserRootFolder().Children.OfType<CollectionFolder>().Where(l => !l.HasImage(ImageType.Primary)).ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();

            _logger.LogDebug("Library {LibraryName} is missing a primary image. Refreshing metadata.", library.Name);
            await _providerManager.RefreshSingleItem(library, new MetadataRefreshOptions(new DirectoryService(_fileSystem)), cancellationToken).ConfigureAwait(false);
        }

        return null;
    }
}
