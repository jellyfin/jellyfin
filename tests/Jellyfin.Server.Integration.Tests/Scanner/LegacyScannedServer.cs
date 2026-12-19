namespace Jellyfin.Server.Integration.Tests.Scanner;

/// <summary>
/// The same server after somebody went back to the legacy scanner.
/// </summary>
public sealed class LegacyScannedServer : ScannedServer
{
    /// <inheritdoc />
    protected override bool UsesNewScanner => false;
}
