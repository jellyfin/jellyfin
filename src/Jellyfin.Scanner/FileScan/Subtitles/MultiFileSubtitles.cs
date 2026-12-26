using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Jellyfin.Scanner.FileScan.Subtitles;

/// <summary>
/// All subtitle formats made of several files.
/// </summary>
internal sealed class MultiFileSubtitles
{
    private readonly IReadOnlyList<IMultiFileSubtitle> _formats;

    /// <summary>
    /// Initializes a new instance of the <see cref="MultiFileSubtitles"/> class.
    /// </summary>
    /// <param name="formats">The formats.</param>
    public MultiFileSubtitles(IEnumerable<IMultiFileSubtitle> formats)
    {
        _formats = formats.ToList();
        Extensions = _formats.SelectMany(f => f.Extensions).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Gets the extensions of the files of all formats.
    /// </summary>
    public IReadOnlyList<string> Extensions { get; }

    /// <summary>
    /// Checks whether a file is part of a subtitle made of several files.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <returns><c>true</c> if it is, so it can be there and still not be recorded.</returns>
    public bool IsPart(string path) => GetFormat(path) is not null;

    /// <summary>
    /// Gets the external files that the media probe records out of those it finds next to one video.
    /// </summary>
    /// <param name="paths">The external files.</param>
    /// <returns>The files that are not part of such a subtitle, and those of each subtitle that are recorded.</returns>
    public IEnumerable<string> GetRecordedPaths(IReadOnlyCollection<string> paths)
        => paths
            .GroupBy(GetFormat)
            .SelectMany(g => g.Key is null ? g : g.Key.GetRecordedPaths(g.ToList()));

    // A file belongs to the first format that has its extension.
    private IMultiFileSubtitle? GetFormat(string path)
    {
        var extension = Path.GetExtension(path);
        return _formats.FirstOrDefault(f => f.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase));
    }
}
