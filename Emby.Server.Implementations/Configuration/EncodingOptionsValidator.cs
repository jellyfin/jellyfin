using System;
using System.IO;
using MediaBrowser.Model.Configuration;

namespace Emby.Server.Implementations.Configuration;

/// <summary>
/// Refuses a new encoder path, because the server starts that program, and a transcoding path that doesn't exist.
/// </summary>
public sealed class EncodingOptionsValidator : IWritableOptionsValidator<EncodingOptions>
{
    /// <inheritdoc />
    /// <exception cref="DirectoryNotFoundException">The new transcoding path doesn't exist.</exception>
    /// <exception cref="InvalidOperationException">The encoder path was changed.</exception>
    public void Validate(EncodingOptions current, EncodingOptions updated)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(updated);

        if (IsNewPath(current.TranscodingTempPath, updated.TranscodingTempPath) && !Directory.Exists(updated.TranscodingTempPath))
        {
            throw new DirectoryNotFoundException($"{updated.TranscodingTempPath} does not exist.");
        }

        if (IsNewPath(current.EncoderAppPath, updated.EncoderAppPath))
        {
            throw new InvalidOperationException("Unable to update encoder app path.");
        }
    }

    private static bool IsNewPath(string? current, string? updated)
        => !string.IsNullOrWhiteSpace(updated) && !string.Equals(current, updated, StringComparison.Ordinal);
}
