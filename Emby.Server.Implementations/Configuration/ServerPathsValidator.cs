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

        ValidatePath(current.CachePath, updated.CachePath);
        ValidatePath(current.MetadataPath, updated.MetadataPath);
    }

    private static void ValidatePath(string? current, string? updated)
    {
        if (string.IsNullOrWhiteSpace(updated) || string.Equals(current, updated, StringComparison.Ordinal))
        {
            return;
        }

        if (!Directory.Exists(updated))
        {
            throw new DirectoryNotFoundException($"{updated} does not exist.");
        }

        var file = Path.Combine(updated, Guid.NewGuid().ToString());
        File.WriteAllText(file, string.Empty);
        File.Delete(file);
    }
}
