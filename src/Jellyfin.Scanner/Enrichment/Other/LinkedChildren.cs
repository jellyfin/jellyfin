using System;
using System.Globalization;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.Enrichment.Other;

/// <summary>
/// Handles the items that a box set or playlist refers to.
/// </summary>
internal static class LinkedChildren
{
    /// <summary>
    /// Checks whether the metadata file of a box set or playlist decides what is in it. For those that the server manages,
    /// the database does.
    /// </summary>
    /// <param name="item">The box set or playlist.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="dataPath">The folder in which the server keeps its own.</param>
    /// <returns><c>true</c> if the links have to be read from the metadata file.</returns>
    public static bool AreDefinedByFile(Folder item, IFileSystem fileSystem, string dataPath)
        => !string.IsNullOrEmpty(item.Path) && !fileSystem.ContainsSubPath(dataPath, item.Path);

    /// <summary>
    /// Combines two lists of links.
    /// </summary>
    /// <param name="source">The links that come first.</param>
    /// <param name="target">The links that follow.</param>
    /// <returns>All links, each item only once.</returns>
    public static LinkedChild[] Merge(LinkedChild[] source, LinkedChild[] target)
        => source.Concat(target).DistinctBy(GetKey).ToArray();

    private static string GetKey(LinkedChild child)
        => child.ItemId is { } id && !id.Equals(default)
            ? id.ToString("N", CultureInfo.InvariantCulture)
#pragma warning disable CS0618 // Links from a file only have a path until the item is found.
            : child.Path ?? string.Empty;
#pragma warning restore CS0618
}
