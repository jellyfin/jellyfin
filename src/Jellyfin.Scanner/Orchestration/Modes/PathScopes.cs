using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Scanner.FileScan;
using Jellyfin.Scanner.Orchestration.Pipeline;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.Orchestration.Modes;

/// <summary>
/// Limits libraries to the folders that some paths are about.
/// </summary>
internal sealed class PathScopes
{
    private readonly IFileSystem _fileSystem;

    /// <summary>
    /// Initializes a new instance of the <see cref="PathScopes"/> class.
    /// </summary>
    /// <param name="fileSystem">The file system.</param>
    public PathScopes(IFileSystem fileSystem)
    {
        _fileSystem = fileSystem;
    }

    /// <summary>
    /// Limits a library.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="paths">The paths. Those that are not in the library are ignored.</param>
    /// <returns>The library with one root for each folder to scan.</returns>
    public ScanLibrary Limit(ScanLibrary library, IReadOnlyCollection<string> paths)
        => library with { Roots = library.Roots.SelectMany(r => Limit(r, paths)).ToList() };

    /// <summary>
    /// Limits a library to folders that another library has as well. They are scanned as they are, not like something that has changed: nothing
    /// next to them is part of it.
    /// </summary>
    /// <param name="library">The library.</param>
    /// <param name="folders">The paths of the folders. Those that are not in the library are ignored.</param>
    /// <returns>The library with one root for each folder to scan.</returns>
    public ScanLibrary LimitToFolders(ScanLibrary library, IReadOnlyCollection<string> folders)
    {
        var outer = folders.Where(f => !SharedFolders.IsInOther(f, folders, _fileSystem)).Select(Path.TrimEndingDirectorySeparator).Distinct(IdentityKey.PathComparer).ToList();
        return library with
        {
            Roots = library.Roots.SelectMany(r => outer.Where(f => _fileSystem.AreEqual(r.Path, f) || _fileSystem.ContainsSubPath(r.Path, f)).Select(f => r with { StartPath = f })).ToList()
        };
    }

    private static bool IsInDisc(string path, string rootPath)
        => path[rootPath.Length..]
            .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Any(IsDiscFolder);

    private static bool IsDiscFolder(string name)
        => string.Equals(name, DiscFolder.DvdFolderName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(name, DiscFolder.BluRayFolderName, StringComparison.OrdinalIgnoreCase);

    private List<LibraryScanRoot> Limit(LibraryScanRoot root, IReadOnlyCollection<string> paths)
    {
        var scopes = new List<LibraryScanRoot>();
        foreach (var path in paths.Select(Path.TrimEndingDirectorySeparator).Distinct())
        {
            if (_fileSystem.AreEqual(root.Path, path))
            {
                return [root];
            }

            if (_fileSystem.ContainsSubPath(root.Path, path))
            {
                scopes.AddRange(GetScopes(root, path));
            }
        }

        // The larger ones first, which can contain the others.
        var result = new List<LibraryScanRoot>();
        foreach (var scope in scopes.OrderBy(s => s.IsRecursive ? 0 : 1).ThenBy(s => s.StartPath!.Length))
        {
            if (!result.Exists(r => _fileSystem.AreEqual(r.StartPath!, scope.StartPath!) || (r.IsRecursive && _fileSystem.ContainsSubPath(r.StartPath!, scope.StartPath!))))
            {
                result.Add(scope);
            }
        }

        return result;
    }

    private IEnumerable<LibraryScanRoot> GetScopes(LibraryScanRoot root, string path)
    {
        // A disc is one item, whatever changed in it.
        while (IsInDisc(path, root.Path))
        {
            path = Path.GetDirectoryName(path)!;
        }

        if (_fileSystem.AreEqual(path, root.Path))
        {
            return [root with { StartPath = root.Path, IsRecursive = false }];
        }

        if (_fileSystem.DirectoryExists(path))
        {
            return [root with { StartPath = path }];
        }

        // What a file is depends on the files next to it, and it can be a version or an extra of one of them.
        if (_fileSystem.FileExists(path))
        {
            return [root with { StartPath = Path.GetDirectoryName(path), IsRecursive = false }];
        }

        // It is gone, maybe together with folders around it. If it was a file, those next to it have to be looked at.
        var parent = Path.GetDirectoryName(path)!;
        while (!_fileSystem.AreEqual(parent, root.Path) && !_fileSystem.DirectoryExists(parent))
        {
            path = parent;
            parent = Path.GetDirectoryName(path)!;
        }

        return [root with { StartPath = path }, root with { StartPath = parent, IsRecursive = false }];
    }
}
