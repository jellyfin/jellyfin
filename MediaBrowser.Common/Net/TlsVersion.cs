namespace MediaBrowser.Common.Net;

/// <summary>
/// The TLS protocol versions that can be set as the minimum for the HTTPS listener.
/// </summary>
public enum TlsVersion
{
    /// <summary>
    /// Use the defaults of the operating system.
    /// </summary>
    Default = 0,

    /// <summary>
    /// TLS 1.2 and newer.
    /// </summary>
    Tls12 = 1,

    /// <summary>
    /// TLS 1.3 and newer.
    /// </summary>
    Tls13 = 2
}
