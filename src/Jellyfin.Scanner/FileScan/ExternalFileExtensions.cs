using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Emby.Naming.Common;
using Jellyfin.Scanner.FileScan.Subtitles;

namespace Jellyfin.Scanner.FileScan;

/// <summary>
/// Knows which extensions go together: those of media files, and those of the subtitles, audio tracks and lyrics that can be next to
/// them.
/// </summary>
/// <remarks>
/// This says nothing about what a media file is. Some extensions, such as <c>.strm</c>, are used for different kinds of media, so
/// everything that goes with one of them goes with the extension. Stage 3 finds out what really is a stream of the item.
/// </remarks>
internal sealed class ExternalFileExtensions
{
    private readonly Dictionary<string, HashSet<string>> _byMediaExtension = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _ofDiscs;

    /// <summary>
    /// Initializes a new instance of the <see cref="ExternalFileExtensions"/> class.
    /// </summary>
    /// <param name="namingOptions">The naming options.</param>
    /// <param name="multiFileSubtitles">The subtitle formats made of several files.</param>
    public ExternalFileExtensions(NamingOptions namingOptions, MultiFileSubtitles multiFileSubtitles)
    {
        string[] tracks = [.. namingOptions.SubtitleFileExtensions, .. multiFileSubtitles.Extensions, .. namingOptions.ExternalAudioFileExtensions];
        _ofDiscs = tracks.ToHashSet(StringComparer.OrdinalIgnoreCase);
        Add(namingOptions.VideoFileExtensions, tracks);
        Add(namingOptions.AudioFileExtensions, namingOptions.LyricFileExtensions);
    }

    /// <summary>
    /// Checks whether a file can be a stream of a media file, going by the extensions.
    /// </summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="mediaPath">The path of the media file.</param>
    /// <param name="isDisc">Whether the media file is a folder with a disc.</param>
    /// <returns><c>true</c> if it can.</returns>
    public bool CanBelongTo(string path, string mediaPath, bool isDisc)
        => (isDisc ? _ofDiscs : _byMediaExtension.GetValueOrDefault(Path.GetExtension(mediaPath)))?.Contains(Path.GetExtension(path)) == true;

    private void Add(IEnumerable<string> mediaExtensions, IReadOnlyList<string> extensions)
    {
        foreach (var mediaExtension in mediaExtensions)
        {
            if (!_byMediaExtension.TryGetValue(mediaExtension, out var known))
            {
                _byMediaExtension[mediaExtension] = known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }

            known.UnionWith(extensions);
        }
    }
}
