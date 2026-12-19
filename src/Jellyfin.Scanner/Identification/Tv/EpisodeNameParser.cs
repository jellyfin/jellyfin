using System;
using System.IO;
using Emby.Naming.Common;
using Emby.Naming.TV;

namespace Jellyfin.Scanner.Identification.Tv;

/// <summary>
/// Reads series, season and episode from file and folder names.
/// </summary>
internal sealed class EpisodeNameParser
{
    private readonly NamingOptions _namingOptions;
    private readonly EpisodeResolver _resolver;

    /// <summary>
    /// Initializes a new instance of the <see cref="EpisodeNameParser"/> class.
    /// </summary>
    /// <param name="namingOptions">The naming options.</param>
    public EpisodeNameParser(NamingOptions namingOptions)
    {
        _namingOptions = namingOptions;
        _resolver = new EpisodeResolver(namingOptions);
    }

    /// <summary>
    /// Parses a path that is known to be an episode.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <param name="isDirectory">Whether it is a folder.</param>
    /// <returns>The result, or <c>null</c> if nothing was recognised.</returns>
    public EpisodeInfo? Parse(string path, bool isDirectory) => _resolver.Resolve(path, isDirectory);

    /// <summary>
    /// Parses a path that may or may not be an episode, accepting only unmistakable names such as <c>Firefly S01E01</c>.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <param name="isDirectory">Whether it is a folder.</param>
    /// <returns>The result, or <c>null</c> if it does not look like an episode.</returns>
    public EpisodeInfo? ParseStrictly(string path, bool isDirectory)
    {
        // Only the name counts. A folder somewhere above must not turn everything in it into episodes.
        var name = Path.DirectorySeparatorChar + Path.GetFileName(path);
        return _resolver.Resolve(name, isDirectory, isNamed: true, isOptimistic: false) is { EpisodeNumber: not null, SeasonNumber: not null } info
            ? info
            : null;
    }

    /// <summary>
    /// Cleans up the name of a series.
    /// </summary>
    /// <param name="folderOrFileNamePart">The name of the series folder, or the part of a file name with the series name.</param>
    /// <returns>The name, without year, or <c>null</c> if it is empty.</returns>
    public string? GetSeriesName(string? folderOrFileNamePart)
        => string.IsNullOrWhiteSpace(folderOrFileNamePart)
            ? null
            : SeriesResolver.Resolve(_namingOptions, folderOrFileNamePart).Name;
}
