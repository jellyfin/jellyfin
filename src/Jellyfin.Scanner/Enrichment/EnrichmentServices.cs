using Jellyfin.Scanner.Enrichment.Images;
using Jellyfin.Scanner.Enrichment.People;
using Jellyfin.Scanner.Enrichment.Probe;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Enrichment;

/// <summary>
/// The services that all enrichers use.
/// </summary>
internal sealed class EnrichmentServices
{
    /// <summary>
    /// Initializes a new instance of the <see cref="EnrichmentServices"/> class.
    /// </summary>
    /// <param name="storedItems">Loads the stored items.</param>
    /// <param name="providers">Runs the metadata providers.</param>
    /// <param name="otherFiles">Probes the versions and parts of videos.</param>
    /// <param name="images">Finds the images.</param>
    /// <param name="people">Finds the people.</param>
    /// <param name="providerManager">The provider manager.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="configurationManager">The server configuration.</param>
    /// <param name="logger">The logger.</param>
    public EnrichmentServices(
        StoredItemLoader storedItems,
        ProviderInvoker providers,
        OtherFilesProber otherFiles,
        ImageEnricher images,
        PeopleEnricher people,
        IProviderManager providerManager,
        IFileSystem fileSystem,
        IServerConfigurationManager configurationManager,
        ILogger<EnrichmentServices> logger)
    {
        StoredItems = storedItems;
        Providers = providers;
        OtherFiles = otherFiles;
        Images = images;
        People = people;
        ProviderManager = providerManager;
        FileSystem = fileSystem;
        ConfigurationManager = configurationManager;
        Logger = logger;
    }

    /// <summary>
    /// Gets the loader of stored items.
    /// </summary>
    public StoredItemLoader StoredItems { get; }

    /// <summary>
    /// Gets the class that runs the metadata providers.
    /// </summary>
    public ProviderInvoker Providers { get; }

    /// <summary>
    /// Gets the class that probes the versions and parts of videos.
    /// </summary>
    public OtherFilesProber OtherFiles { get; }

    /// <summary>
    /// Gets the class that finds the images.
    /// </summary>
    public ImageEnricher Images { get; }

    /// <summary>
    /// Gets the class that finds the people.
    /// </summary>
    public PeopleEnricher People { get; }

    /// <summary>
    /// Gets the provider manager.
    /// </summary>
    public IProviderManager ProviderManager { get; }

    /// <summary>
    /// Gets the file system.
    /// </summary>
    public IFileSystem FileSystem { get; }

    /// <summary>
    /// Gets the server configuration.
    /// </summary>
    public IServerConfigurationManager ConfigurationManager { get; }

    /// <summary>
    /// Gets the logger.
    /// </summary>
    public ILogger<EnrichmentServices> Logger { get; }
}
