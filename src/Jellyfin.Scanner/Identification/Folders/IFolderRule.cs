using System.Collections.Generic;
using MediaBrowser.Controller.Scanning;

namespace Jellyfin.Scanner.Identification.Folders;

/// <summary>
/// Decides what a folder stands for. The rules are asked in order and the first answer counts.
/// </summary>
internal interface IFolderRule
{
    /// <summary>
    /// Gets the order, which follows the resolver priorities of the legacy scanner.
    /// </summary>
    int Order { get; }

    /// <summary>
    /// Classifies a folder.
    /// </summary>
    /// <param name="folder">The folder. Never the library root.</param>
    /// <param name="parents">The folders above it, starting below the library root.</param>
    /// <param name="metadataPaths">The container metadata files the scan found in the folder.</param>
    /// <param name="context">The scan context.</param>
    /// <returns>What the folder stands for, or <c>null</c> if this rule does not apply.</returns>
    LibraryFolder? Classify(
        FolderListing folder,
        IReadOnlyList<LibraryFolder> parents,
        IReadOnlyList<string> metadataPaths,
        ScanContext context);
}
