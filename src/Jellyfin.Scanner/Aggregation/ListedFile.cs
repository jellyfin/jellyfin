using System;
using System.IO;
using System.Linq;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.Aggregation;

/// <summary>
/// Gets the size and dates of a file as they were when Stage 1 listed its folder.
/// </summary>
/// <remarks>
/// This saves asking the file system again. It also is what has to be stored: a file can change while Stage 3 reads it, and only if the
/// dates are from before does the next scan notice that.
/// </remarks>
internal static class ListedFile
{
    /// <summary>
    /// Gets the size and dates of a scanned file.
    /// </summary>
    /// <param name="file">The file, or <c>null</c> if there is none, for example in a refresh of the metadata.</param>
    /// <returns>The size and dates, or <c>null</c> if they are not known.</returns>
    public static FileSystemMetadata? Get(ScannedFile? file)
        => file switch
        {
            null => null,

            // The file system does not report any for a folder either.
            { IsDirectory: true } => new FileSystemMetadata { FullName = file.Path, Name = Path.GetFileName(file.Path), Exists = true, IsDirectory = true },
            _ => Create(file.Path, file.Size, file.LastModifiedUtc, file.CreatedUtc)
        };

    /// <summary>
    /// Gets the size and dates of another version or an additional part of a video.
    /// </summary>
    /// <param name="primary">The video that it belongs to.</param>
    /// <param name="path">The path of the file.</param>
    /// <returns>The size and dates, or <c>null</c> if they are not known.</returns>
    public static FileSystemMetadata? Get(IdentifiedItem primary, string path)
    {
        ArgumentNullException.ThrowIfNull(primary);

        return primary.Candidate?.Info.OtherFiles.FirstOrDefault(f => string.Equals(f.Path, path, StringComparison.Ordinal)) is { } file
            ? Create(path, file.Size, file.LastModifiedUtc, file.CreatedUtc)
            : null;
    }

    private static FileSystemMetadata? Create(string path, long size, DateTime lastModifiedUtc, DateTime createdUtc)
        => lastModifiedUtc == default || createdUtc == default
            ? null
            : new FileSystemMetadata
            {
                FullName = path,
                Name = Path.GetFileName(path),
                Exists = true,
                Length = size,
                LastWriteTimeUtc = lastModifiedUtc,
                CreationTimeUtc = createdUtc
            };
}
