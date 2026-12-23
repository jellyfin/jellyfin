using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Orchestration.Modes;

/// <summary>
/// Remembers the unchanged files that are in the same folder as a new or changed one, or one that has to be refreshed. It can be a
/// version or a part of one of them.
/// </summary>
internal sealed class UnchangedSiblings
{
    private readonly Dictionary<string, List<ScannedFile>> _filesByFolder = new(StringComparer.Ordinal);
    private readonly HashSet<string> _changedFolders = new(StringComparer.Ordinal);
    private List<ScannedFile> _files = [];
    private string? _folder;
    private bool _isChanged;
    private bool _needsRefresh;

    /// <summary>
    /// Gets the folders with new or changed files.
    /// </summary>
    public HashSet<string> ChangedFolders { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Adds a file. Those of a folder come one after the other.
    /// </summary>
    /// <param name="file">The file.</param>
    public void Add(ScannedFile file)
    {
        var folder = GetFolder(file.Path);
        if (!string.Equals(folder, _folder, StringComparison.Ordinal))
        {
            CompleteFolder();
            _folder = folder;
        }

        if (file.ChangeKind == FileChangeKind.Unchanged)
        {
            _files.Add(file);
            _needsRefresh |= file.NeedsRefresh;
        }
        else
        {
            _isChanged = true;
            ChangedFolders.Add(folder);
        }
    }

    /// <summary>
    /// Gets the unchanged files next to some others, after all files were added.
    /// </summary>
    /// <param name="paths">The paths of files that are new or changed, or have to be refreshed.</param>
    /// <returns>The files.</returns>
    public IEnumerable<ScannedFile> Get(IEnumerable<string> paths)
    {
        CompleteFolder();
        return paths.Select(GetFolder).Distinct().SelectMany(f => _filesByFolder.GetValueOrDefault(f) ?? []);
    }

    /// <summary>
    /// Gets the unchanged files next to all new or changed ones, after all files were added.
    /// </summary>
    /// <returns>The files.</returns>
    public IEnumerable<ScannedFile> GetAll()
    {
        CompleteFolder();
        return _changedFolders.SelectMany(f => _filesByFolder[f]);
    }

    private static string GetFolder(string path) => Path.GetDirectoryName(path) ?? string.Empty;

    private void CompleteFolder()
    {
        if ((_isChanged || _needsRefresh) && _files.Count > 0)
        {
            _filesByFolder[_folder!] = _files;
            if (_isChanged)
            {
                _changedFolders.Add(_folder!);
            }
        }

        _files = [];
        _isChanged = false;
        _needsRefresh = false;
    }
}
