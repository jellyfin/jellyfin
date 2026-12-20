using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Scanner.FileScan;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identification.Folders;

/// <summary>
/// Recognises box sets, which are marked in the folder name or with a <c>collection.xml</c>.
/// </summary>
internal sealed class BoxSetFolderRule : IFolderRule
{
    /// <inheritdoc />
    public int Order => 60;

    /// <inheritdoc />
    public LibraryFolder? Classify(
        FolderListing folder,
        IReadOnlyList<LibraryFolder> parents,
        IReadOnlyList<string> metadataPaths,
        ScanContext context)
        => BoxSetFolder.IsBoxSet(folder.Name, metadataPaths.Select(Path.GetFileName).OfType<string>())
            ? new LibraryFolder(folder.Path, ContainerKind.BoxSet)
            : null;
}
