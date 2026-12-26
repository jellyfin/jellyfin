using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using IgnoreMatcher = global::Ignore.Ignore;

namespace Jellyfin.Scanner.FileScan.Ignore;

/// <summary>
/// A parsed <c>.ignore</c> file.
/// </summary>
internal sealed class IgnoreFile
{
    private readonly IgnoreMatcher _matcher;

    private IgnoreFile(string path, IgnoreMatcher matcher, IReadOnlyList<string> patterns)
    {
        Path = path;
        _matcher = matcher;
        Patterns = patterns;
    }

    /// <summary>
    /// Gets the path of the file.
    /// </summary>
    public string Path { get; }

    /// <summary>
    /// Gets the valid patterns in the file.
    /// </summary>
    public IReadOnlyList<string> Patterns { get; }

    /// <summary>
    /// Gets a value indicating whether the file excludes everything, which is what a file without valid patterns means.
    /// </summary>
    public bool ExcludesEverything => Patterns.Count == 0;

    /// <summary>
    /// Parses the content of an <c>.ignore</c> file. Invalid patterns are skipped.
    /// </summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="content">The content of the file.</param>
    /// <returns>The parsed file.</returns>
    public static IgnoreFile Parse(string path, string content)
    {
        var matcher = new IgnoreMatcher();
        var patterns = new List<string>();

        foreach (var pattern in content.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                matcher.Add(pattern);
                patterns.Add(pattern);
            }
            catch (RegexParseException)
            {
                // A typo in one line must not disable the other lines.
            }
        }

        return new IgnoreFile(path, matcher, patterns);
    }

    /// <summary>
    /// Checks whether the file excludes a path.
    /// </summary>
    /// <param name="path">The full path.</param>
    /// <param name="isDirectory">Whether the path is a folder.</param>
    /// <param name="usesBackslashes">Whether backslashes in the path are directory separators.</param>
    /// <returns><c>true</c> if the path is excluded.</returns>
    public bool IsIgnored(string path, bool isDirectory, bool usesBackslashes)
    {
        if (ExcludesEverything)
        {
            return true;
        }

        // The matcher only knows forward slashes. See https://github.com/jellyfin/jellyfin/issues/15484
        var pathToCheck = usesBackslashes ? path.Replace('\\', '/') : path;

        // Patterns such as "folder/" only match folders, which are recognised by the trailing slash.
        if (isDirectory)
        {
            pathToCheck = pathToCheck.TrimEnd('/') + "/";
        }

        return _matcher.IsIgnored(pathToCheck);
    }
}
