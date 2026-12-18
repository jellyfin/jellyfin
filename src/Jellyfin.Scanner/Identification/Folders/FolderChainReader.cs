using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identification.Folders;

/// <summary>
/// Works out what each folder between the library root and a file stands for.
/// </summary>
/// <remarks>
/// The legacy scanner gets this by resolving folders from the top down before it looks at any file. Here it starts with
/// the file, so the folders above it are classified when the first file below them is, and the result is kept for the others.
/// </remarks>
internal sealed class FolderChainReader
{
    private readonly FolderCache<IReadOnlyList<LibraryFolder>> _cache = new();
    private readonly FolderReader _folders;
    private readonly IReadOnlyList<IFolderRule> _rules;

    /// <summary>
    /// Initializes a new instance of the <see cref="FolderChainReader"/> class.
    /// </summary>
    /// <param name="folders">The folder reader.</param>
    /// <param name="rules">The folder rules.</param>
    public FolderChainReader(FolderReader folders, IEnumerable<IFolderRule> rules)
    {
        _folders = folders;
        _rules = rules.OrderBy(r => r.Order).ToList();
    }

    /// <summary>
    /// Gets the folders a file lies in.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The folders, starting below the library root. Empty for a file in the library root.</returns>
    public IReadOnlyList<LibraryFolder> GetFolders(ScannedFile file, ScanContext context)
        => GetChain(Path.GetDirectoryName(file.Path), file.ContainerMetadataPaths, context);

    private IReadOnlyList<LibraryFolder> GetChain(string? path, IReadOnlyList<string> metadataPaths, ScanContext context)
    {
        if (string.IsNullOrEmpty(path) || FolderReader.IsRoot(path, context))
        {
            return [];
        }

        return _cache.GetOrCreate(
            context,
            path,
            () =>
            {
                var parents = GetChain(Path.GetDirectoryName(path), metadataPaths, context);
                return [.. parents, Classify(path, parents, metadataPaths, context)];
            });
    }

    private LibraryFolder Classify(string path, IReadOnlyList<LibraryFolder> parents, IReadOnlyList<string> metadataPaths, ScanContext context)
    {
        var folder = _folders.Read(path, context);
        if (context.CollectionType is not (CollectionType.music or CollectionType.books) && _folders.GetDiscKind(folder, context) is not null)
        {
            return new LibraryFolder(path, null) { IsItem = true };
        }

        var ownMetadataPaths = metadataPaths.Where(p => string.Equals(Path.GetDirectoryName(p), path, StringComparison.Ordinal)).ToList();
        return _rules.Select(r => r.Classify(folder, parents, ownMetadataPaths, context)).FirstOrDefault(f => f is not null)
            ?? new LibraryFolder(path, ContainerKind.Folder);
    }
}
