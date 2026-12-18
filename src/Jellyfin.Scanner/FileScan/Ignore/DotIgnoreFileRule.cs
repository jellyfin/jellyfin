using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.FileScan.Ignore;

/// <summary>
/// Applies the <c>.ignore</c> files that users put into their libraries.
/// </summary>
/// <remarks>
/// The closest <c>.ignore</c> file at or above a path applies. The search never leaves the library: looking above
/// it can hit network mounts that the library has nothing to do with. Lookups are cached per <see cref="ScanContext"/>,
/// so an edited file takes effect with the next scan.
/// </remarks>
internal sealed class DotIgnoreFileRule : IScanIgnoreRule
{
    private const string FileName = ".ignore";

    private readonly ConditionalWeakTable<ScanContext, IgnoreFileCache> _caches = new();
    private readonly IFileSystem _fileSystem;
    private readonly Func<string, string> _readAllText;

    /// <summary>
    /// Initializes a new instance of the <see cref="DotIgnoreFileRule"/> class.
    /// </summary>
    /// <param name="fileSystem">The file system.</param>
    public DotIgnoreFileRule(IFileSystem fileSystem)
        : this(fileSystem, File.ReadAllText)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DotIgnoreFileRule"/> class that reads file contents with a custom function.
    /// </summary>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="readAllText">Reads the content of a file. <see cref="IFileSystem"/> cannot do that.</param>
    internal DotIgnoreFileRule(IFileSystem fileSystem, Func<string, string> readAllText)
    {
        _fileSystem = fileSystem;
        _readAllText = readAllText;
    }

    /// <inheritdoc />
    public string Name => ".ignore files";

    /// <inheritdoc />
    public bool ShouldIgnore(FileSystemMetadata fileInfo, ScanContext context)
    {
        var directory = fileInfo.IsDirectory ? fileInfo.FullName : Path.GetDirectoryName(fileInfo.FullName);
        if (string.IsNullOrEmpty(directory))
        {
            return false;
        }

        var ignoreFile = FindIgnoreFile(directory, _caches.GetValue(context, c => CreateCache(c.Root)));

        return ignoreFile is not null
            && ignoreFile.IsIgnored(fileInfo.FullName, fileInfo.IsDirectory, OperatingSystem.IsWindows());
    }

    /// <inheritdoc />
    public IReadOnlyList<LibraryScanExclusion> GetLibraryExclusions(LibraryScanRoot root)
    {
        var ignoreFile = FindIgnoreFile(Path.TrimEndingDirectorySeparator(root.Path), CreateCache(root));

        return ignoreFile is null
            ? []
            :
            [
                new LibraryScanExclusion
                {
                    SourcePath = ignoreFile.Path,
                    Patterns = ignoreFile.Patterns,
                    ExcludesEverything = ignoreFile.ExcludesEverything
                }
            ];
    }

    private IgnoreFile? FindIgnoreFile(string directory, IgnoreFileCache cache)
    {
        if (cache.ByDirectory.TryGetValue(directory, out var ignoreFile))
        {
            return ignoreFile;
        }

        var path = Path.Join(directory, FileName);
        if (_fileSystem.FileExists(path))
        {
            ignoreFile = IgnoreFile.Parse(path, _readAllText(path));
        }
        else if (!_fileSystem.AreEqual(directory, cache.StopDirectory)
            && Path.GetDirectoryName(directory) is { Length: > 0 } parent)
        {
            ignoreFile = FindIgnoreFile(parent, cache);
        }

        cache.ByDirectory[directory] = ignoreFile;
        return ignoreFile;
    }

    // A library can have nested roots, and a scan can cover only a part of a root. In both cases an .ignore file
    // further up in the library still applies.
    private IgnoreFileCache CreateCache(LibraryScanRoot root)
    {
        var outermost = root.Path;
        foreach (var pathInfo in root.LibraryOptions.PathInfos)
        {
            if (!string.IsNullOrEmpty(pathInfo.Path) && _fileSystem.ContainsSubPath(pathInfo.Path, outermost))
            {
                outermost = pathInfo.Path;
            }
        }

        return new IgnoreFileCache(outermost);
    }

    private sealed record IgnoreFileCache(string StopDirectory)
    {
        public ConcurrentDictionary<string, IgnoreFile?> ByDirectory { get; } = new(StringComparer.Ordinal);
    }
}
