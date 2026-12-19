using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.IO;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Persistence.Deletion;

/// <summary>
/// Deletes what the server itself stored on disk about deleted items, such as images. Never touches media.
/// </summary>
internal sealed class ItemFileCleaner
{
    private readonly IServerConfigurationManager _configurationManager;
    private readonly IExternalDataManager _externalDataManager;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger<ItemFileCleaner> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ItemFileCleaner"/> class.
    /// </summary>
    /// <param name="configurationManager">The configuration manager.</param>
    /// <param name="externalDataManager">Deletes data that was extracted from media files.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="logger">The logger.</param>
    public ItemFileCleaner(
        IServerConfigurationManager configurationManager,
        IExternalDataManager externalDataManager,
        IFileSystem fileSystem,
        ILogger<ItemFileCleaner> logger)
    {
        _configurationManager = configurationManager;
        _externalDataManager = externalDataManager;
        _fileSystem = fileSystem;
        _logger = logger;
    }

    /// <summary>
    /// Gets or sets what deletes a folder with everything in it.
    /// </summary>
    public Action<string> DeleteFolder { get; set; } = path => Directory.Delete(path, true);

    /// <summary>
    /// Deletes the files of items that are not stored any more.
    /// </summary>
    /// <param name="items">The items.</param>
    public void Delete(IEnumerable<BaseItem> items)
    {
        foreach (var item in items)
        {
            foreach (var path in GetFolders(item).Where(_fileSystem.DirectoryExists))
            {
                try
                {
                    DeleteFolder(path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogError(ex, "Error deleting {Path}", path);
                }
            }

            _externalDataManager.DeleteExternalItemFiles(item);
        }
    }

    private IEnumerable<string> GetFolders(BaseItem item)
    {
        yield return item.GetInternalMetadataPath();

        // Items like genres have their folder among the data of the server. An artist can also have one in the library.
        var paths = _configurationManager.ApplicationPaths;
        var byNamePath = item switch
        {
            Genre => paths.GenrePath,
            MusicArtist => paths.ArtistsPath,
            MusicGenre => paths.MusicGenrePath,
            Person => paths.PeoplePath,
            Studio => paths.StudioPath,
            _ => null
        };
        if (!string.IsNullOrEmpty(byNamePath) && !string.IsNullOrEmpty(item.Path) && _fileSystem.ContainsSubPath(byNamePath, item.Path))
        {
            yield return item.Path;
        }
    }
}
