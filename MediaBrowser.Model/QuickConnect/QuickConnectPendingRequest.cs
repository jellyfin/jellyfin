using System;

namespace MediaBrowser.Model.QuickConnect;

/// <summary>
/// Stores sanitized metadata for a pending quick connect request.
/// </summary>
public class QuickConnectPendingRequest
{
    /// <summary>
    /// Initializes a new instance of the <see cref="QuickConnectPendingRequest"/> class.
    /// </summary>
    /// <param name="code">The user facing code used to identify this request.</param>
    /// <param name="deviceName">The requesting device name.</param>
    /// <param name="appName">The requesting app name.</param>
    /// <param name="appVersion">The requesting app version.</param>
    /// <param name="dateAdded">The UTC time when the request was created.</param>
    public QuickConnectPendingRequest(
        string code,
        string deviceName,
        string appName,
        string appVersion,
        DateTime dateAdded)
    {
        Code = code;
        DeviceName = deviceName;
        AppName = appName;
        AppVersion = appVersion;
        DateAdded = dateAdded;
    }

    /// <summary>
    /// Gets the user facing code used so the user can quickly differentiate this request from others.
    /// </summary>
    public string Code { get; }

    /// <summary>
    /// Gets the requesting device name.
    /// </summary>
    public string DeviceName { get; }

    /// <summary>
    /// Gets the requesting app name.
    /// </summary>
    public string AppName { get; }

    /// <summary>
    /// Gets the requesting app version.
    /// </summary>
    public string AppVersion { get; }

    /// <summary>
    /// Gets the DateTime that this request was created.
    /// </summary>
    public DateTime DateAdded { get; }
}
