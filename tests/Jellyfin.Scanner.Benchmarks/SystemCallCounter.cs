using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace Jellyfin.Scanner.Benchmarks;

/// <summary>
/// Counts the system calls between the marks of the plugin in the output of <c>strace -f -y</c>.
/// </summary>
public static partial class SystemCallCounter
{
    /// <summary>
    /// Counts the calls.
    /// </summary>
    /// <param name="trace">The trace.</param>
    /// <param name="mediaPath">The folder of the libraries.</param>
    /// <param name="dataPath">The folder of the server.</param>
    /// <returns>The number of calls by kind and area, such as <c>trace.open.media</c>.</returns>
    public static SortedDictionary<string, double> Count(TextReader trace, string mediaPath, string dataPath)
    {
        var counts = new SortedDictionary<string, double>(StringComparer.Ordinal);
        var isRunning = false;
        while (trace.ReadLine() is { } line)
        {
            if (line.Contains("/scanner-benchmark-", StringComparison.Ordinal))
            {
                isRunning = line.Contains("/scanner-benchmark-start", StringComparison.Ordinal);
            }

            // The second half of an interrupted call has no name at this place, so nothing is counted twice.
            if (!isRunning || CallRegex().Match(line) is not { Success: true } match)
            {
                continue;
            }

            var kind = match.Groups[1].Value switch
            {
                "open" or "openat" => "open",
                "stat" or "lstat" or "newfstatat" or "statx" or "access" or "faccessat" or "faccessat2" or "readlink" or "readlinkat" => "stat",
                "fstat" => "fstat",
                "getdents64" => "list",
                "read" or "pread64" or "readv" or "preadv" => "read",
                "write" or "pwrite64" or "writev" or "pwritev" => "write",
                "connect" => "connect",
                "execve" => "start",
                _ => null
            };
            if (kind is null)
            {
                continue;
            }

            var area = line.Contains(mediaPath, StringComparison.Ordinal)
                ? "media"
                : !line.Contains(dataPath, StringComparison.Ordinal) ? "other" : line.Contains("jellyfin.db", StringComparison.Ordinal) ? "database" : "data";
            var name = kind switch
            {
                "start" => line.Contains("/ffprobe\"", StringComparison.Ordinal) ? "trace.start.ffprobe" : "trace.start.other",
                "connect" => line.Contains("AF_INET", StringComparison.Ordinal) ? "trace.connect.internet" : "trace.connect.local",
                _ => $"trace.{kind}.{area}"
            };
            counts[name] = counts.GetValueOrDefault(name) + 1;
        }

        return counts;
    }

    [GeneratedRegex(@"^(?:\[pid\s+)?\d+\]?\s+([a-z0-9]+)\(")]
    private static partial Regex CallRegex();
}
