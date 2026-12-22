using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Emby.Naming.Common;
using Emby.Naming.TV;
using Jellyfin.Extensions;

namespace Jellyfin.Scanner.Identification.Tv;

/// <summary>
/// Reads series, season and episode from file and folder names.
/// </summary>
internal sealed partial class EpisodeNameParser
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
    /// Parses a path that may or may not be an episode, accepting only names with both numbers, such as <c>Firefly S01E01</c> and
    /// <c>Firefly 1x01</c>. See <see cref="IsUnmistakable"/> for whether that is enough to call it one.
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
    /// Checks whether the names alone make a file an episode. <c>S01E01</c> always does. <c>1x01</c> also occurs in the names of
    /// movies, so the folder has to be named after the same series.
    /// </summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="isDirectory">Whether it is a folder, such as that of a DVD.</param>
    /// <returns><c>true</c> if it cannot be anything else.</returns>
    public bool IsUnmistakable(string path, bool isDirectory)
    {
        if (ParseStrictly(path, isDirectory) is not { } info)
        {
            return false;
        }

        var name = Path.GetFileName(path);
        return LetteredNumbersRegex().IsMatch(name)
            || (CrossedNumbersRegex().IsMatch(name)
                && Simplify(GetSeriesName(info.SeriesName)) is { Length: > 0 } series
                && string.Equals(series, Simplify(GetSeriesName(Path.GetDirectoryName(path))), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Checks whether a folder can be that of the series in the name of a file. Often one of the names is longer than the other,
    /// such as <c>Doctor Who (2005)</c> and <c>Doctor.Who.2005.S01E01</c>.
    /// </summary>
    /// <param name="folderPath">The path of the folder.</param>
    /// <param name="fileNamePart">The part of the file name with the series name.</param>
    /// <returns><c>false</c> if the file names another series.</returns>
    public bool CanBeFolderOf(string folderPath, string? fileNamePart)
    {
        var series = Simplify(GetSeriesName(fileNamePart));
        var folder = Simplify(GetSeriesName(folderPath));
        return folder.Contains(series, StringComparison.OrdinalIgnoreCase)
            || (folder.Length > 0 && series.Contains(folder, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Cleans up the name of a series.
    /// </summary>
    /// <param name="folderOrFileNamePart">The name of the series folder, or the part of a file name with the series name.</param>
    /// <returns>The name, without year, or <c>null</c> if it is empty.</returns>
    public string? GetSeriesName(string? folderOrFileNamePart) => Resolve(folderOrFileNamePart)?.Name;

    /// <summary>
    /// Groups files by the series in their names. Two series with the same name are told apart by the year, if the files have one.
    /// </summary>
    /// <typeparam name="T">The type that stands for a file.</typeparam>
    /// <param name="files">The files.</param>
    /// <param name="getFileNamePart">Gets the part of the file name with the series name.</param>
    /// <returns>The files of each series.</returns>
    public IReadOnlyList<IReadOnlyList<T>> GroupBySeries<T>(IEnumerable<T> files, Func<T, string?> getFileNamePart)
    {
        return files
            .Select(f => (File: f, Series: Resolve(getFileNamePart(f))))
            .GroupBy(f => f.Series?.Name, StringComparer.OrdinalIgnoreCase)
            .SelectMany(g => HasSeveralYears(g) ? g.GroupBy(f => f.Series?.Year) : g.GroupBy(_ => (int?)null))
            .Select(g => g.Select(f => f.File).ToList())
            .ToList();

        // A file without a year can be of any of them. If there is only one, it is of that one.
        static bool HasSeveralYears(IEnumerable<(T File, SeriesInfo? Series)> files)
            => files.Select(f => f.Series?.Year).Where(y => y is not null).Distinct().Count() > 1;
    }

    private static string Simplify(string? name) => string.Concat((name ?? string.Empty).RemoveDiacritics().Where(char.IsLetterOrDigit));

    private SeriesInfo? Resolve(string? folderOrFileNamePart)
        => string.IsNullOrWhiteSpace(folderOrFileNamePart) ? null : SeriesResolver.Resolve(_namingOptions, folderOrFileNamePart);

    // "S01E01", "s1.e1" and "Season 1 Episode 1".
    [GeneratedRegex(@"(?<![\p{L}\p{N}])s(eason)?[ ._-]*[0-9]+[][ ._x-]*e(p|pisode)?[ ._-]*[0-9]+", RegexOptions.IgnoreCase)]
    private static partial Regex LetteredNumbersRegex();

    // "1x01", but neither "16x9" nor "1920x1080".
    [GeneratedRegex("(?<![0-9])[0-9]{1,2}x[0-9]{2,3}(?![0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex CrossedNumbersRegex();
}
