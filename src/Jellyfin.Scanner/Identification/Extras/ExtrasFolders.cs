using System.Collections.Generic;
using System.Linq;
using Emby.Naming.Common;
using Jellyfin.Scanner.Identification.Folders;
using MediaBrowser.Controller.Scanning;

namespace Jellyfin.Scanner.Identification.Extras;

/// <summary>
/// Knows which folders only hold extras of what is around them, such as <c>trailers</c>.
/// </summary>
internal sealed class ExtrasFolders
{
    private readonly NamingOptions _namingOptions;
    private readonly FolderReader _folders;

    /// <summary>
    /// Initializes a new instance of the <see cref="ExtrasFolders"/> class.
    /// </summary>
    /// <param name="namingOptions">The naming options.</param>
    /// <param name="folders">The folder reader.</param>
    public ExtrasFolders(NamingOptions namingOptions, FolderReader folders)
    {
        _namingOptions = namingOptions;
        _folders = folders;
    }

    /// <summary>
    /// Finds the folders with extras that lie directly in another one.
    /// </summary>
    /// <param name="folderPath">The path of the folder around them.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The paths. Directly in the library there is nothing an extra could belong to.</returns>
    public IEnumerable<string> Find(string folderPath, ScanContext context)
        => FolderReader.IsRoot(folderPath, context)
            ? []
            : _folders.ReadNeighbour(folderPath, context).Subfolders.Where(f => _namingOptions.AllExtrasTypesFolderNames.ContainsKey(f.Name)).Select(f => f.FullName);
}
