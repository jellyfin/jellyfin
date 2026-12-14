using System.Threading.Tasks;
using MediaBrowser.Model.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Prometheus;

namespace Jellyfin.Server.Extensions;

/// <summary>
/// Extensions for serving prometheus metrics on a dedicated port.
/// </summary>
public static class MetricsExtensions
{
    /// <summary>
    /// Gets the dedicated metrics port, if one is configured and usable.
    /// </summary>
    /// <param name="config">The server configuration.</param>
    /// <param name="httpPort">The main http port.</param>
    /// <param name="httpsPort">The main https port, or <c>null</c> when https is not used.</param>
    /// <returns>The dedicated metrics port, or <c>null</c> when metrics are served on the main port.</returns>
    public static int? GetDedicatedMetricsPort(ServerConfiguration config, int httpPort, int? httpsPort)
    {
        var port = config.MetricsListenPort;
        if (!config.EnableMetrics || port <= 0 || port == httpPort || port == httpsPort)
        {
            return null;
        }

        return port;
    }

    /// <summary>
    /// Serves only <c>/metrics</c> on the dedicated metrics port; every other request on that port gets a 404.
    /// </summary>
    /// <param name="app">The application builder.</param>
    /// <param name="port">The dedicated metrics port.</param>
    /// <returns>The updated application builder.</returns>
    public static IApplicationBuilder UseDedicatedMetricsPort(this IApplicationBuilder app, int port)
    {
        // Gate on the socket's local port, not the Host header, which the client controls.
        return app.MapWhen(
            context => context.Connection.LocalPort == port,
            metricsApp =>
            {
                metricsApp.UseMetricServer("/metrics");
                metricsApp.Run(context =>
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return Task.CompletedTask;
                });
            });
    }
}
