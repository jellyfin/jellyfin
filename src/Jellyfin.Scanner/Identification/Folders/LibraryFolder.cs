using MediaBrowser.Controller.Scanning.Model;

namespace Jellyfin.Scanner.Identification.Folders;

/// <summary>
/// What a folder between the library root and a file stands for.
/// </summary>
/// <param name="Path">The path of the folder.</param>
/// <param name="Kind">The container, or <c>null</c> if the folder only exists for the single item in it, such as the
/// folder of a movie.</param>
internal sealed record LibraryFolder(string Path, ContainerKind? Kind)
{
    /// <summary>
    /// Gets a value indicating whether the folder is itself a media item, such as a DVD. What lies in it is part of it.
    /// </summary>
    public bool IsItem { get; init; }

    /// <summary>
    /// Gets a value indicating whether <see cref="Kind"/> was only concluded from the names of the files in the folder.
    /// </summary>
    public bool IsGuess { get; init; }

    /// <summary>
    /// Gets the number of a season or of a disc.
    /// </summary>
    public int? Number { get; init; }

    /// <summary>
    /// Gets the name of the folder.
    /// </summary>
    public string Name => System.IO.Path.GetFileName(Path);

    /// <summary>
    /// Gets the container key.
    /// </summary>
    public ContainerKey? Container => Kind is { } kind ? ContainerKey.FromPath(kind, Path) : null;
}
