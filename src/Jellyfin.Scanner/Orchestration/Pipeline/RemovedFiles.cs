using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Orchestration.Pipeline;

/// <summary>
/// The files of a library that are gone and have not turned up anywhere else yet.
/// </summary>
internal sealed class RemovedFiles
{
    private readonly ConcurrentDictionary<Guid, ScannedFile> _files = [];

    /// <summary>
    /// Adds a file.
    /// </summary>
    /// <param name="file">The file.</param>
    public void Add(ScannedFile file) => _files[file.KnownItemId!.Value] = file;

    /// <summary>
    /// Checks whether the file of an item is gone.
    /// </summary>
    /// <param name="itemId">The ID of the item.</param>
    /// <returns><c>true</c> if it is.</returns>
    public bool Contains(Guid itemId) => _files.ContainsKey(itemId);

    /// <summary>
    /// Takes out files whose items are somewhere else now.
    /// </summary>
    /// <param name="itemIds">The IDs of the items.</param>
    public void Remove(IEnumerable<Guid> itemIds)
    {
        foreach (var id in itemIds)
        {
            _files.TryRemove(id, out _);
        }
    }

    /// <summary>
    /// Gets the files.
    /// </summary>
    /// <returns>The files, by path.</returns>
    public IReadOnlyList<ScannedFile> GetAll() => _files.Values.OrderBy(f => f.Path, IdentityKey.PathComparer).ToList();
}
