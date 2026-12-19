using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Emby.Naming.Common;
using Emby.Naming.Video;
using Jellyfin.Scanner.Identification.Folders;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identification.Photo;

/// <summary>
/// Recognises photo albums, which are all folders with photos in them.
/// </summary>
internal sealed class PhotoFolderRule : IFolderRule
{
    private readonly NamingOptions _namingOptions;
    private readonly PhotoRules _photos;

    /// <summary>
    /// Initializes a new instance of the <see cref="PhotoFolderRule"/> class.
    /// </summary>
    /// <param name="namingOptions">The naming options.</param>
    /// <param name="photos">The photo rules.</param>
    public PhotoFolderRule(NamingOptions namingOptions, PhotoRules photos)
    {
        _namingOptions = namingOptions;
        _photos = photos;
    }

    /// <inheritdoc />
    public int Order => 30;

    /// <inheritdoc />
    public LibraryFolder? Classify(
        FolderListing folder,
        IReadOnlyList<LibraryFolder> parents,
        IReadOnlyList<string> metadataPaths,
        ScanContext context)
    {
        if (!PhotoRules.AreEnabled(context))
        {
            return null;
        }

        var videoNames = folder.Files
            .Where(f => VideoResolver.IsVideoFile(f.FullName, _namingOptions))
            .Select(f => Path.GetFileNameWithoutExtension(f.Name))
            .ToList();

        return folder.Files.Any(f => _photos.IsPhoto(f.FullName) && !videoNames.Any(v => IsNamedAfter(Path.GetFileNameWithoutExtension(f.Name), v)))
            ? new LibraryFolder(folder.Path, ContainerKind.PhotoAlbum)
            : null;
    }

    // Has to agree with how the file scan assigns images to videos.
    private static bool IsNamedAfter(string imageName, string videoName)
        => imageName.StartsWith(videoName, StringComparison.OrdinalIgnoreCase)
            && (imageName.Length == videoName.Length || !char.IsLetterOrDigit(imageName[videoName.Length]));
}
