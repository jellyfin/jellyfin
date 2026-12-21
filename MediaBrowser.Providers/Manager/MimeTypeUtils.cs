using System;
using System.Diagnostics.CodeAnalysis;
using System.Net.Mime;

namespace MediaBrowser.Providers.Manager;

/// <summary>
/// Helpers for MIME types reported by remote image hosts.
/// </summary>
internal static class MimeTypeUtils
{
    // Amazon AWS S3 uses this non standard MIME type for files uploaded without a content type.
    // It won't go away anytime soon.
    private const string S3BinaryOctetStream = "binary/octet-stream";

    /// <summary>
    /// Checks whether a MIME type is missing or a generic binary type.
    /// </summary>
    /// <param name="mimeType">The MIME type.</param>
    /// <returns><c>true</c> if the MIME type is null, application/octet-stream or binary/octet-stream.</returns>
    public static bool IsGenericBinary([NotNullWhen(false)] string? mimeType)
        => mimeType is null
            || mimeType.Equals(MediaTypeNames.Application.Octet, StringComparison.OrdinalIgnoreCase)
            || mimeType.Equals(S3BinaryOctetStream, StringComparison.OrdinalIgnoreCase);
}
