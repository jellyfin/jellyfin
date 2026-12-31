using System;
using System.IO;

namespace Emby.Server.Implementations.Configuration;

/// <summary>
/// The check for folders in the settings that all validators share.
/// </summary>
internal static class FolderValidator
{
    /// <summary>
    /// Refuses a new folder that doesn't exist or isn't writable. An empty path means the default and is allowed.
    /// </summary>
    /// <param name="current">The path that is in use.</param>
    /// <param name="updated">The path to save.</param>
    /// <exception cref="DirectoryNotFoundException">The new folder doesn't exist.</exception>
    /// <exception cref="UnauthorizedAccessException">The new folder isn't writable.</exception>
    public static void Validate(string? current, string? updated)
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
