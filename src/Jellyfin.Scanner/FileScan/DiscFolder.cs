namespace Jellyfin.Scanner.FileScan;

/// <summary>
/// The names that make up a DVD or BluRay folder structure.
/// </summary>
internal static class DiscFolder
{
    /// <summary>
    /// The folder with the content of a DVD. It only counts if it holds at least one file with
    /// <see cref="DvdVideoExtension"/>.
    /// </summary>
    public const string DvdFolderName = "VIDEO_TS";

    /// <summary>
    /// The index file of a DVD. Next to it are the other files of the DVD.
    /// </summary>
    public const string DvdIndexFileName = "VIDEO_TS.IFO";

    /// <summary>
    /// The extension of the video files of a DVD.
    /// </summary>
    public const string DvdVideoExtension = ".vob";

    /// <summary>
    /// The folder with the content of a BluRay disc.
    /// </summary>
    public const string BluRayFolderName = "BDMV";
}
