using System;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.FileScan;

/// <summary>
/// Reads the dates of metadata files and images.
/// </summary>
internal static class FileDates
{
    /// <summary>
    /// Gets when a file was changed or put where it is. A copied file keeps the date of its last change, but not that of its
    /// creation.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <returns>The time, in UTC.</returns>
    public static DateTime GetLastChange(FileSystemMetadata file)
        => file.LastWriteTimeUtc > file.CreationTimeUtc ? file.LastWriteTimeUtc : file.CreationTimeUtc;

    /// <summary>
    /// Checks whether metadata has to be looked at again, although nobody asked for it.
    /// </summary>
    /// <param name="lastRefreshedUtc">When it was refreshed without an error, or <c>null</c> if it never was.</param>
    /// <param name="intervalDays">After how many days the library wants it to be refreshed. Zero means never.</param>
    /// <returns><c>true</c> if it is due.</returns>
    public static bool IsRefreshDue(DateTime? lastRefreshedUtc, int intervalDays)
        => lastRefreshedUtc is not { } date || (intervalDays > 0 && (DateTime.UtcNow - date).TotalDays >= intervalDays);
}
