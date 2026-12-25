using System;
using System.IO;
using MediaBrowser.Model.LiveTv;

namespace Emby.Server.Implementations.Configuration;

/// <summary>
/// Refuses a new recording path that can't be used.
/// </summary>
public sealed class LiveTvOptionsValidator : IWritableOptionsValidator<LiveTvOptions>
{
    /// <inheritdoc />
    /// <exception cref="DirectoryNotFoundException">A new path doesn't exist.</exception>
    /// <exception cref="UnauthorizedAccessException">A new path isn't writable.</exception>
    public void Validate(LiveTvOptions current, LiveTvOptions updated)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(updated);

        FolderValidator.Validate(current.RecordingPath, updated.RecordingPath);
        FolderValidator.Validate(current.MovieRecordingPath, updated.MovieRecordingPath);
        FolderValidator.Validate(current.SeriesRecordingPath, updated.SeriesRecordingPath);
    }
}
