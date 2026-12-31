using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Aggregation.Containers;

/// <summary>
/// Finds out which container a file or folder physically lies in.
/// </summary>
internal static class ContainerPaths
{
    /// <summary>
    /// Finds the nearest container above a path. That is not always the last one in the chain: a season can exist without
    /// a folder, and an episode can belong to a series whose folder it does not lie in.
    /// </summary>
    /// <param name="path">The path, or <c>null</c> for something without one.</param>
    /// <param name="containers">The containers.</param>
    /// <returns>The container, or <c>null</c> if the path lies directly in the library root.</returns>
    public static ContainerKey? FindParent(string? path, IEnumerable<ContainerKey> containers)
        => path is null
            ? null
            : containers.Where(c => c.Kind != ContainerKind.ExtrasOwner && c.Path is not null && IsBelow(path, c.Path)).MaxBy(c => c.Path!.Length);

    /// <summary>
    /// Finds the container that another one is in.
    /// </summary>
    /// <param name="key">The container.</param>
    /// <param name="containers">The containers of a file in it.</param>
    /// <returns>The container, or <c>null</c> if the other one is directly in the library.</returns>
    public static ContainerKey? FindOuter(ContainerKey key, IEnumerable<ContainerKey> containers) => key.Parent ?? FindParent(key.Path, containers);

    private static bool IsBelow(string path, string folderPath)
        => path.Length > folderPath.Length
            && path.StartsWith(folderPath, StringComparison.Ordinal)
            && path[folderPath.Length] is var separator
            && (separator == Path.DirectorySeparatorChar || separator == Path.AltDirectorySeparatorChar);
}
