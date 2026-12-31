using System;
using System.IO;
using MediaBrowser.Common.Net;

namespace Emby.Server.Implementations.Configuration;

/// <summary>
/// Refuses a new certificate path that doesn't exist.
/// </summary>
public sealed class NetworkConfigurationValidator : IWritableOptionsValidator<NetworkConfiguration>
{
    /// <inheritdoc />
    /// <exception cref="FileNotFoundException">The new certificate doesn't exist.</exception>
    public void Validate(NetworkConfiguration current, NetworkConfiguration updated)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(updated);

        if (!string.IsNullOrWhiteSpace(updated.CertificatePath)
            && !string.Equals(current.CertificatePath, updated.CertificatePath, StringComparison.Ordinal)
            && !File.Exists(updated.CertificatePath))
        {
            throw new FileNotFoundException($"Certificate file '{updated.CertificatePath}' does not exist.");
        }
    }
}
