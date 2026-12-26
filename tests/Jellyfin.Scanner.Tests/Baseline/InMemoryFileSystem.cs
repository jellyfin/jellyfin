using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MediaBrowser.Model.IO;
using MediaBrowser.Providers.Plugins;

namespace Jellyfin.Scanner.Tests.Baseline;

/// <summary>
/// An <see cref="IFileSystem"/> that only knows the entries a test added to it. It never touches the disk, and
/// every operation that would change files throws. The only files that can be written are the responses online providers keep.
/// As on every system, paths can have any separator that it knows, and are always reported with its own one.
/// </summary>
internal sealed class InMemoryFileSystem : IFileSystem, IResponseFileStore
{
    private const string ShortcutExtension = ".mblink";

    private readonly Dictionary<string, FileSystemMetadata> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _shortcuts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, MemoryStream> _responses = new(StringComparer.Ordinal);
    private readonly HashSet<string> _unreadableDirectories = new(StringComparer.Ordinal);

    /// <summary>
    /// Gets the time at which every file was changed last.
    /// </summary>
    public static DateTime Timestamp { get; } = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// Gets or sets what happens before a directory is listed.
    /// </summary>
    public Action<string>? Listing { get; set; }

    /// <summary>
    /// Gets or sets what happens before a single file or directory is looked at.
    /// </summary>
    public Action<string>? Checking { get; set; }

    public IEnumerable<string> DirectoryPaths => _entries.Values.Where(e => e.IsDirectory).Select(e => e.FullName);

    public void AddFile(string path, long length = 1024)
    {
        path = Normalize(path);
        AddDirectory(Path.GetDirectoryName(path)!);
        _entries[path] = CreateEntry(path, isDirectory: false, exists: true, length);
    }

    /// <summary>
    /// Adds a file that was changed at another time than the others.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <param name="length">The size.</param>
    /// <param name="lastWriteTimeUtc">The time of the last change.</param>
    public void AddFile(string path, long length, DateTime lastWriteTimeUtc)
    {
        AddFile(path, length);
        _entries[Normalize(path)].LastWriteTimeUtc = lastWriteTimeUtc;
    }

    /// <summary>
    /// Removes a file, or a folder with everything in it. The folder around it stays.
    /// </summary>
    /// <param name="path">The path.</param>
    public void Remove(string path)
    {
        path = Normalize(path);
        foreach (var entry in _entries.Keys.Where(e => e == path || ContainsSubPath(path, e)).ToList())
        {
            _entries.Remove(entry);
        }
    }

    /// <summary>
    /// Moves a file, or a folder with everything in it. The files themselves do not change.
    /// </summary>
    /// <param name="source">The path.</param>
    /// <param name="destination">The new path.</param>
    public void Move(string source, string destination)
    {
        source = Normalize(source);
        foreach (var entry in _entries.Values.Where(e => e.FullName == source || ContainsSubPath(source, e.FullName)).ToList())
        {
            _entries.Remove(entry.FullName);
            var path = destination + entry.FullName[source.Length..];
            if (entry.IsDirectory)
            {
                AddDirectory(path);
            }
            else
            {
                AddFile(path, entry.Length, entry.LastWriteTimeUtc);
            }
        }
    }

    /// <summary>
    /// Makes a directory readable again.
    /// </summary>
    /// <param name="path">The directory.</param>
    public void MakeReadable(string path) => _unreadableDirectories.Remove(Normalize(path));

    public void AddDirectory(string path)
    {
        for (var current = Normalize(path); !string.IsNullOrEmpty(current) && !_entries.ContainsKey(current); current = Path.GetDirectoryName(current))
        {
            _entries[current] = CreateEntry(current, isDirectory: true, exists: true);
        }
    }

    public void AddShortcut(string path, string target)
    {
        AddFile(path);
        _shortcuts[Normalize(path)] = target;
    }

    /// <summary>
    /// Makes listing a directory fail, as it does when a network share goes offline.
    /// </summary>
    /// <param name="path">The directory.</param>
    public void MakeUnreadable(string path) => _unreadableDirectories.Add(Normalize(path));

    public bool IsShortcut(string filename)
        => string.Equals(Path.GetExtension(filename), ShortcutExtension, StringComparison.OrdinalIgnoreCase);

    public string? ResolveShortcut(string filename) => _shortcuts.GetValueOrDefault(Normalize(filename));

    public bool FileExists(string path) => Check(path) is { IsDirectory: false };

    public bool DirectoryExists(string path) => Check(path) is { IsDirectory: true };

    public FileSystemMetadata GetFileSystemInfo(string path)
        => Check(path) ?? CreateEntry(path, isDirectory: !Path.HasExtension(path), exists: false);

    public FileSystemMetadata GetFileInfo(string path)
        => Check(path) is { IsDirectory: false } file ? file : CreateEntry(path, isDirectory: false, exists: false);

    public FileSystemMetadata GetDirectoryInfo(string path)
        => Check(path) is { IsDirectory: true } directory ? directory : CreateEntry(path, isDirectory: true, exists: false);

    public IEnumerable<FileSystemMetadata> GetFileSystemEntries(string path, bool recursive = false)
    {
        var directory = Path.TrimEndingDirectorySeparator(Normalize(path));
        Listing?.Invoke(directory);
        if (Find(directory) is not { IsDirectory: true })
        {
            throw new DirectoryNotFoundException($"Not in the in-memory file system: {path}");
        }

        if (_unreadableDirectories.Contains(directory))
        {
            throw new IOException($"Unreadable in the in-memory file system: {path}");
        }

        // Real file systems give no order either, but a fixed one keeps the tests repeatable.
        return _entries.Values
            .Where(e => recursive
                ? ContainsSubPath(directory, e.FullName)
                : string.Equals(Path.GetDirectoryName(e.FullName), directory, StringComparison.Ordinal))
            .OrderBy(e => e.FullName, StringComparer.Ordinal)
            .ToList();
    }

    public IEnumerable<FileSystemMetadata> GetDirectories(string path, bool recursive = false)
        => GetFileSystemEntries(path, recursive).Where(e => e.IsDirectory);

    public IEnumerable<FileSystemMetadata> GetFiles(string path, bool recursive = false)
        => GetFileSystemEntries(path, recursive).Where(e => !e.IsDirectory);

    public IEnumerable<FileSystemMetadata> GetFiles(string path, string searchPattern, bool recursive = false)
        => GetFiles(path, searchPattern, null, false, recursive);

    public IEnumerable<FileSystemMetadata> GetFiles(string path, IReadOnlyList<string>? extensions, bool enableCaseSensitiveExtensions, bool recursive)
        => GetFiles(path, "*", extensions, enableCaseSensitiveExtensions, recursive);

    public IEnumerable<FileSystemMetadata> GetFiles(string path, string searchPattern, IReadOnlyList<string>? extensions, bool enableCaseSensitiveExtensions, bool recursive)
    {
        if (!string.Equals(searchPattern, "*", StringComparison.Ordinal))
        {
            throw new NotSupportedException($"Search patterns are not supported: {searchPattern}");
        }

        if (Find(path) is not { IsDirectory: true })
        {
            return [];
        }

        var comparison = enableCaseSensitiveExtensions ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        return GetFiles(path, recursive).Where(f => extensions is not { Count: > 0 } || extensions.Contains(f.Extension, comparison));
    }

    public IEnumerable<string> GetDirectoryPaths(string path, bool recursive = false)
        => GetDirectories(path, recursive).Select(e => e.FullName);

    public IEnumerable<string> GetFilePaths(string path, bool recursive = false)
        => GetFiles(path, recursive).Select(e => e.FullName);

    public IEnumerable<string> GetFilePaths(string path, string[]? extensions, bool enableCaseSensitiveExtensions, bool recursive)
        => GetFiles(path, extensions, enableCaseSensitiveExtensions, recursive).Select(e => e.FullName);

    public IEnumerable<string> GetFileSystemEntryPaths(string path, bool recursive = false)
        => Find(path) is { IsDirectory: true } ? GetFileSystemEntries(path, recursive).Select(e => e.FullName) : [];

    public DateTime GetCreationTimeUtc(FileSystemMetadata info) => info.CreationTimeUtc;

    public DateTime GetCreationTimeUtc(string path) => GetFileSystemInfo(path).CreationTimeUtc;

    public DateTime GetLastWriteTimeUtc(FileSystemMetadata info) => info.LastWriteTimeUtc;

    public DateTime GetLastWriteTimeUtc(string path) => GetFileSystemInfo(path).LastWriteTimeUtc;

    public string GetFileNameWithoutExtension(FileSystemMetadata info)
        => info.IsDirectory ? info.Name : Path.GetFileNameWithoutExtension(info.FullName);

    public bool AreEqual(string path1, string path2)
        => !string.IsNullOrWhiteSpace(path1)
            && !string.IsNullOrWhiteSpace(path2)
            && string.Equals(Path.TrimEndingDirectorySeparator(path1), Path.TrimEndingDirectorySeparator(path2), StringComparison.Ordinal);

    public bool ContainsSubPath(string parentPath, string path)
    {
        var parent = Path.TrimEndingDirectorySeparator(parentPath);
        return path.Length > parent.Length
            && path.StartsWith(parent, StringComparison.Ordinal)
            && (Path.EndsInDirectorySeparator(parent) || path[parent.Length] == Path.DirectorySeparatorChar);
    }

    public bool IsPathFile(string path)
        => !path.Contains("://", StringComparison.Ordinal) || path.StartsWith("file://", StringComparison.OrdinalIgnoreCase);

    Stream IResponseFileStore.OpenRead(string path)
        => _responses.TryGetValue(Normalize(path), out var content) ? new MemoryStream(content.ToArray(), writable: false) : throw new FileNotFoundException(path);

    Stream IResponseFileStore.Create(string path)
    {
        path = Normalize(path);
        AddFile(path);

        // Responses that are too old are fetched again.
        _entries[path].LastWriteTimeUtc = DateTime.UtcNow;
        return _responses[path] = new MemoryStream();
    }

    public string MakeAbsolutePath(string folderPath, string filePath) => Path.GetFullPath(filePath, folderPath);

    public string GetValidFilename(string filename) => filename;

    public IEnumerable<FileSystemMetadata> GetDrives() => throw Unsupported();

    public void CreateShortcut(string shortcutPath, string target) => throw Unsupported();

    public void MoveDirectory(string source, string destination) => throw Unsupported();

    public void SwapFiles(string file1, string file2) => throw Unsupported();

    public void DeleteFile(string path) => throw Unsupported();

    public void SetHidden(string path, bool isHidden) => throw Unsupported();

    public void SetAttributes(string path, bool isHidden, bool readOnly) => throw Unsupported();

    private static NotSupportedException Unsupported() => new("A library scan is not expected to do this.");

    private static string Normalize(string path) => path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);

    private static FileSystemMetadata CreateEntry(string path, bool isDirectory, bool exists, long length = 0)
        => new()
        {
            FullName = Normalize(path),
            Name = Path.GetFileName(path),
            Extension = Path.GetExtension(path),
            IsDirectory = isDirectory,
            Exists = exists,
            Length = length,

            // The server's file system does not report dates for directories.
            CreationTimeUtc = isDirectory ? default : Timestamp,
            LastWriteTimeUtc = isDirectory ? default : Timestamp
        };

    private FileSystemMetadata? Check(string path)
    {
        Checking?.Invoke(Normalize(path));
        return Find(path);
    }

    private FileSystemMetadata? Find(string path) => _entries.GetValueOrDefault(Path.TrimEndingDirectorySeparator(Normalize(path)));
}
