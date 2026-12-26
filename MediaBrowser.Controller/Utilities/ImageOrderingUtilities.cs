using System;
using System.Text.RegularExpressions;

namespace MediaBrowser.Controller.Utilities;

/// <summary>
/// Provides helpers for ordering item images by filename priority and numeric index.
/// </summary>
public static class ImageOrderingUtilities
{
    /// <summary>
    /// Priority value assigned to images that don't match any known naming pattern.
    /// </summary>
    public const int UnknownImagePriority = 10000;

    private static readonly Regex _trailingDigits = new(
        @"\d+$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    /// <summary>
    /// Extracts numeric index from image filename for proper sorting within priority groups.
    /// Ensures natural number ordering (e.g., fanart1, fanart2, ..., fanart10 instead of fanart1, fanart10, fanart2).
    /// </summary>
    /// <param name="path">The full path to the image file.</param>
    /// <returns>The trailing number, or -1 if there is none so that e.g. backdrop.jpg sorts before backdrop1.jpg.</returns>
    public static int GetNumericImageIndex(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return -1;
        }

        var fileName = System.IO.Path.GetFileNameWithoutExtension(path.Replace('\\', '/'));
        var match = _trailingDigits.Match(fileName);
        if (!match.Success)
        {
            return -1;
        }

        return int.TryParse(match.Value, out var index) ? index : int.MaxValue;
    }

    /// <summary>
    /// Determines the ordering priority for an image based on its filename and media context.
    /// Lower values indicate higher priority. Values are spaced by 100 so new patterns can be added in between.
    /// </summary>
    /// <param name="path">The full path to the image file.</param>
    /// <param name="mediaFileName">The media filename prefix (without extension) for media-specific matching.</param>
    /// <returns>A priority value. Lower values sort earlier.</returns>
    public static int GetImageOrderPriority(string? path, string? mediaFileName)
    {
        if (string.IsNullOrEmpty(path))
        {
            return UnknownImagePriority;
        }

        var normalizedPath = path.Replace('\\', '/');
        var fileName = System.IO.Path.GetFileNameWithoutExtension(normalizedPath);

        if (IsMediaSpecificFanart(fileName, mediaFileName))
        {
            return 0;
        }

        if (fileName.Equals("fanart", StringComparison.OrdinalIgnoreCase) &&
            !normalizedPath.Contains("/extrafanart/", StringComparison.OrdinalIgnoreCase))
        {
            return 100;
        }

        if (fileName.StartsWith("fanart-", StringComparison.OrdinalIgnoreCase) &&
            !normalizedPath.Contains("/extrafanart/", StringComparison.OrdinalIgnoreCase))
        {
            return 200;
        }

        if (fileName.Equals("background", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("background-", StringComparison.OrdinalIgnoreCase))
        {
            return 300;
        }

        if (fileName.Equals("art", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("art-", StringComparison.OrdinalIgnoreCase))
        {
            return 400;
        }

        if (normalizedPath.Contains("/extrafanart/", StringComparison.OrdinalIgnoreCase) ||
            normalizedPath.StartsWith("extrafanart/", StringComparison.OrdinalIgnoreCase))
        {
            return 500;
        }

        if (fileName.Equals("backdrop", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("backdrop", StringComparison.OrdinalIgnoreCase))
        {
            return 600;
        }

        return UnknownImagePriority;
    }

    private static bool IsMediaSpecificFanart(string fileName, string? mediaFileName)
    {
        if (string.IsNullOrEmpty(mediaFileName))
        {
            return false;
        }

        var expectedName = $"{mediaFileName}-fanart";
        return fileName.Equals(expectedName, StringComparison.OrdinalIgnoreCase);
    }
}
