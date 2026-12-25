#nullable disable

#pragma warning disable CS1591

using System.Net;
using MediaBrowser.Common;
using Microsoft.AspNetCore.Http;

namespace MediaBrowser.Controller
{
    /// <summary>
    /// Interface IServerApplicationHost.
    /// </summary>
    public interface IServerApplicationHost : IApplicationHost
    {
        bool CoreStartupHasCompleted { get; }

        /// <summary>
        /// Gets the HTTP server port.
        /// </summary>
        /// <value>The HTTP server port.</value>
        int HttpPort { get; }

        /// <summary>
        /// Gets the name of the friendly.
        /// </summary>
        /// <value>The name of the friendly.</value>
        string FriendlyName { get; }

        /// <summary>
        /// Gets or sets the path to the backup archive used to restore upon restart.
        /// </summary>
        string RestoreBackupPath { get; set; }

        /// <summary>
        /// Gets a URL specific for the request.
        /// </summary>
        /// <param name="request">The <see cref="HttpRequest"/> instance.</param>
        /// <returns>An accessible URL.</returns>
        string GetSmartApiUrl(HttpRequest request);

        /// <summary>
        /// Gets a URL specific for the request.
        /// </summary>
        /// <param name="remoteAddr">The remote <see cref="IPAddress"/> of the connection.</param>
        /// <returns>An accessible URL.</returns>
        string GetSmartApiUrl(IPAddress remoteAddr);

        /// <summary>
        /// Gets a URL specific for the request.
        /// </summary>
        /// <param name="hostname">The hostname used in the connection.</param>
        /// <returns>An accessible URL.</returns>
        string GetSmartApiUrl(string hostname);

        /// <summary>
        /// Gets an URL that can be used to access the API over LAN.
        /// </summary>
        /// <param name="ipAddress">An optional IP address to use.</param>
        /// <returns>The API URL.</returns>
        string GetApiUrlForLocalAccess(IPAddress ipAddress = null);

        /// <summary>
        /// Gets a local (LAN) URL that can be used to access the API.
        /// </summary>
        /// <param name="hostname">The hostname to use in the URL.</param>
        /// <param name="port">The port to use for the URL. If null, the internal HTTP port is used.</param>
        /// <returns>The API URL.</returns>
        string GetLocalApiUrl(string hostname, int? port = null);

        string ExpandVirtualPath(string path);

        string ReverseVirtualPath(string path);
    }
}
