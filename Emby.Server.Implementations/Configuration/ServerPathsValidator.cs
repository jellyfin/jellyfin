using System;
using System.IO;
using MediaBrowser.Model.Configuration;

namespace Emby.Server.Implementations.Configuration;

/// <summary>
/// Refuses a new cache or metadata path that can't be used, because the server would not start with it.
/// </summary>
public sealed class ServerPathsValidator : IWritableOptionsValidator<ServerConfiguration>
{
    /// <inheritdoc />
    /// <exception cref="DirectoryNotFoundException">A new path doesn't exist.</exception>
    /// <exception cref="UnauthorizedAccessException">A new path isn't writable.</exception>
    public void Validate(ServerConfiguration current, ServerConfiguration updated)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(updated);

        FolderValidator.Validate(current.CachePath, updated.CachePath);
        FolderValidator.Validate(current.MetadataPath, updated.MetadataPath);
    }
}
