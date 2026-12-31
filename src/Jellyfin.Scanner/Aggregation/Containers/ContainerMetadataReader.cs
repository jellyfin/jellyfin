using System;
using System.Linq;
using Jellyfin.Scanner.Identification.Folders;
using Jellyfin.Scanner.Identification.Sidecars;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Aggregation.Containers;

/// <summary>
/// Reads what the metadata file of a container, such as <c>tvshow.nfo</c>, says about its identity.
/// </summary>
/// <remarks>
/// It looks into the folder of the container instead of at the files that Stage 1 attached to the media file. An episode
/// next to the season folder it belongs to does not have the <c>season.nfo</c>, and it can be the first one to ask.
/// </remarks>
internal sealed class ContainerMetadataReader
{
    private readonly FolderReader _folders;
    private readonly SidecarHintReader _sidecars;

    /// <summary>
    /// Initializes a new instance of the <see cref="ContainerMetadataReader"/> class.
    /// </summary>
    /// <param name="folders">The folder reader.</param>
    /// <param name="sidecars">The sidecar reader.</param>
    public ContainerMetadataReader(FolderReader folders, SidecarHintReader sidecars)
    {
        _folders = folders;
        _sidecars = sidecars;
    }

    /// <summary>
    /// Reads a metadata file.
    /// </summary>
    /// <param name="folderPath">The folder of the container.</param>
    /// <param name="fileName">The name of the file.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>The hints. Empty if there is no such file.</returns>
    public ParsedMediaInfo Read(string folderPath, string fileName, ScanContext context)
    {
        var file = _folders.ReadNeighbour(folderPath, context).Files.FirstOrDefault(f => string.Equals(f.Name, fileName, StringComparison.OrdinalIgnoreCase));
        return file is null ? ParsedMediaInfo.Empty : _sidecars.Read(file.FullName, context)?.Info ?? ParsedMediaInfo.Empty;
    }
}
