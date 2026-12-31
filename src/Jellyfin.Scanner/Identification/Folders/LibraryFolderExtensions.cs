using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identification.Folders;

/// <summary>
/// Helpers for the folders above a file.
/// </summary>
internal static class LibraryFolderExtensions
{
    /// <summary>
    /// Gets the container keys, outermost first.
    /// </summary>
    /// <param name="folders">The folders.</param>
    /// <returns>The keys.</returns>
    public static IReadOnlyList<ContainerKey> GetContainers(this IEnumerable<LibraryFolder> folders)
        => folders.Select(f => f.Container).OfType<ContainerKey>().ToList();

    /// <summary>
    /// Gets the container keys for an item that is no episode. A series or season is only a folder to it.
    /// </summary>
    /// <param name="folders">The folders.</param>
    /// <returns>The keys, outermost first.</returns>
    public static IReadOnlyList<ContainerKey> GetContainersWithoutSeries(this IEnumerable<LibraryFolder> folders)
        => folders
            .Select(f => f.Kind is ContainerKind.Series or ContainerKind.Season ? f with { Kind = ContainerKind.Folder } : f)
            .GetContainers();

    /// <summary>
    /// Checks whether a file lies in a folder that is a media item itself.
    /// </summary>
    /// <param name="folders">The folders.</param>
    /// <returns><c>true</c> if it does.</returns>
    public static bool AreInsideItem(this IEnumerable<LibraryFolder> folders) => folders.Any(f => f.IsItem);

    /// <summary>
    /// Gets the container metadata file with the given name.
    /// </summary>
    /// <param name="metadataPaths">The container metadata files.</param>
    /// <param name="fileName">The file name.</param>
    /// <returns>The path, or <c>null</c> if there is none.</returns>
    public static string? FindMetadata(this IEnumerable<string> metadataPaths, string fileName)
        => metadataPaths.FirstOrDefault(p => string.Equals(Path.GetFileName(p), fileName, StringComparison.OrdinalIgnoreCase));
}
