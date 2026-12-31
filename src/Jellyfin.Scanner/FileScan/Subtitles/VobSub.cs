using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Jellyfin.Scanner.FileScan.Subtitles;

/// <summary>
/// A VobSub subtitle: the .idx index, which has the language of each track, and the .sub payload.
/// </summary>
/// <remarks>
/// The media probe records the .idx of a pair, the .sub without its .idx, and neither for an .idx without its .sub, which it
/// cannot read. It pairs them like ffprobe does: in the same folder, with the same name in the same case.
/// </remarks>
internal sealed class VobSub : IMultiFileSubtitle
{
    private const string IndexExtension = ".idx";
    private const string PayloadExtension = ".sub";

    /// <inheritdoc />
    public IReadOnlyList<string> Extensions { get; } = [IndexExtension, PayloadExtension];

    /// <inheritdoc />
    public IEnumerable<string> GetRecordedPaths(IReadOnlyCollection<string> paths)
    {
        var indexes = GetKeys(paths, IndexExtension);
        var payloads = GetKeys(paths, PayloadExtension);
        return paths.Where(p => HasExtension(p, IndexExtension) ? payloads.Contains(GetKey(p)) : !indexes.Contains(GetKey(p)));
    }

    private static HashSet<string> GetKeys(IEnumerable<string> paths, string extension)
        => paths.Where(p => HasExtension(p, extension)).Select(GetKey).ToHashSet(StringComparer.Ordinal);

    private static bool HasExtension(string path, string extension)
        => Path.GetExtension(path.AsSpan()).Equals(extension, StringComparison.OrdinalIgnoreCase);

    private static string GetKey(string path) => Path.Join(Path.GetDirectoryName(path), Path.GetFileNameWithoutExtension(path));
}
