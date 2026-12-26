using System.Collections.Generic;

namespace Jellyfin.Scanner.FileScan.Subtitles;

/// <summary>
/// A subtitle format that is made of several files next to the video, of which the media probe records only some, depending on
/// which of them are there.
/// </summary>
internal interface IMultiFileSubtitle
{
    /// <summary>
    /// Gets the extensions of its files. Those that are not subtitle extensions of the naming options are collected only for it.
    /// </summary>
    IReadOnlyList<string> Extensions { get; }

    /// <summary>
    /// Gets the files that the media probe records out of those it finds.
    /// </summary>
    /// <param name="paths">The files next to one video that have one of the <see cref="Extensions"/>.</param>
    /// <returns>The files that are recorded.</returns>
    IEnumerable<string> GetRecordedPaths(IReadOnlyCollection<string> paths);
}
