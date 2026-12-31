using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Scanner.Persistence;

/// <summary>
/// Gives each version of a video its own copy of the images that the server has downloaded or extracted for the main one. They are in a
/// folder of the main one, which is deleted together with it, and a version can take its place.
/// </summary>
internal sealed class VersionImages
{
    private readonly IServerConfigurationManager _configurationManager;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger<VersionImages> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="VersionImages"/> class.
    /// </summary>
    /// <param name="configurationManager">The configuration manager.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="logger">The logger.</param>
    public VersionImages(IServerConfigurationManager configurationManager, IFileSystem fileSystem, ILogger<VersionImages> logger)
    {
        _configurationManager = configurationManager;
        _fileSystem = fileSystem;
        _logger = logger;
    }

    /// <summary>
    /// Gets or sets what copies a file, and creates the folder it is copied to.
    /// </summary>
    public Action<string, string> CopyFile { get; set; } = (source, destination) =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(source, destination, true);
    };

    /// <summary>
    /// Copies the images, and has the versions point to the copies. Images next to the media stay as they are.
    /// </summary>
    /// <param name="plan">The plan. It must not be applied yet.</param>
    public void Copy(PersistencePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var videos = plan.Operations.Where(o => o.Kind != PersistenceOperationKind.Delete).Select(o => o.Item).OfType<Video>().Where(v => v.ExtraType is null);
        foreach (var video in videos)
        {
            var folder = video.GetInternalMetadataPath();
            if (Array.Exists(video.ImageInfos, i => IsOfAnotherItem(i, folder)))
            {
                video.ImageInfos = Array.ConvertAll(video.ImageInfos, i => IsOfAnotherItem(i, folder) ? Copy(i, folder) : i);
            }
        }
    }

    private bool IsOfAnotherItem(ItemImageInfo image, string folder)
        => image.IsLocalFile
            && _fileSystem.ContainsSubPath(_configurationManager.ApplicationPaths.InternalMetadataPath, image.Path)
            && !_fileSystem.ContainsSubPath(folder, image.Path)
            && _fileSystem.FileExists(image.Path);

    private ItemImageInfo Copy(ItemImageInfo image, string folder)
    {
        var path = Path.Combine(folder, Path.GetFileName(image.Path));
        try
        {
            CopyFile(image.Path, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "Error copying {Path}", image.Path);
            return image;
        }

        return new ItemImageInfo
        {
            Path = path,
            Type = image.Type,
            DateModified = image.DateModified,
            Width = image.Width,
            Height = image.Height,
            BlurHash = image.BlurHash
        };
    }
}
