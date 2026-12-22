using System;
using System.IO;
using System.Linq;
using MediaBrowser.Controller.Drawing;

namespace Jellyfin.Scanner.Identification.Photo;

/// <summary>
/// Tells photos from the images that belong to a folder or a video.
/// </summary>
internal sealed class PhotoRules
{
    private static readonly string[] _folderImageNames = ["folder", "thumb", "landscape", "fanart", "backdrop", "poster", "cover", "logo", "default"];

    private readonly IImageProcessor _imageProcessor;

    /// <summary>
    /// Initializes a new instance of the <see cref="PhotoRules"/> class.
    /// </summary>
    /// <param name="imageProcessor">The image processor.</param>
    public PhotoRules(IImageProcessor imageProcessor)
    {
        _imageProcessor = imageProcessor;
    }

    /// <summary>
    /// Checks whether a file is an image.
    /// </summary>
    /// <param name="path">The path of the file.</param>
    /// <returns><c>true</c> if it is.</returns>
    public bool IsImage(string path)
        => _imageProcessor.SupportedInputFormats.Contains(Path.GetExtension(path).TrimStart('.'), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Checks whether an image is a photo, and not artwork of the folder.
    /// </summary>
    /// <param name="path">The path of the image.</param>
    /// <returns><c>true</c> if it is.</returns>
    public bool IsPhoto(string path)
        => IsImage(path) && !_folderImageNames.Any(n => Path.GetFileName(path).StartsWith(n, StringComparison.OrdinalIgnoreCase));
}
