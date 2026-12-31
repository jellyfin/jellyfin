using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Jellyfin.Server.Extensions;
using MediaBrowser.Model.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Jellyfin.Server.Tests
{
    public class MetricsExtensionsTests
    {
        private const int HttpPort = 8096;
        private const int HttpsPort = 8920;
        private const int MetricsPort = 9100;

        [Theory]
        [InlineData(true, MetricsPort, MetricsPort)]
        [InlineData(false, MetricsPort, null)]
        [InlineData(true, 0, null)]
        [InlineData(true, -1, null)]
        [InlineData(true, HttpPort, null)]
        [InlineData(true, HttpsPort, null)]
        public void GetDedicatedMetricsPort_ReturnsPortOnlyWhenUsable(bool enableMetrics, int metricsListenPort, int? expected)
        {
            var config = new ServerConfiguration { EnableMetrics = enableMetrics, MetricsListenPort = metricsListenPort };

            Assert.Equal(expected, MetricsExtensions.GetDedicatedMetricsPort(config, HttpPort, HttpsPort));
        }

        [Fact]
        public void GetDedicatedMetricsPort_NoHttps_AllowsHttpsPortNumber()
        {
            var config = new ServerConfiguration { EnableMetrics = true, MetricsListenPort = HttpsPort };

            Assert.Equal(HttpsPort, MetricsExtensions.GetDedicatedMetricsPort(config, HttpPort, null));
        }

        [Theory]
        [InlineData(MetricsPort, "/metrics", HttpStatusCode.OK, "# HELP")]
        [InlineData(MetricsPort, "/System/Info/Public", HttpStatusCode.NotFound, "")]
        [InlineData(HttpPort, "/System/Info/Public", HttpStatusCode.OK, "app")]
        public async Task UseDedicatedMetricsPort_RoutesByLocalPort(int localPort, string path, HttpStatusCode expectedStatus, string expectedBodyStart)
        {
            using var host = await new HostBuilder()
                .ConfigureWebHost(webHost => webHost
                    .UseTestServer()
                    .Configure(app =>
                    {
                        // TestServer has no socket; take the local port from a test header.
                        app.Use((context, next) =>
                        {
                            context.Connection.LocalPort = int.Parse(context.Request.Headers["X-Local-Port"]!, CultureInfo.InvariantCulture);
                            return next(context);
                        });
                        app.UseDedicatedMetricsPort(MetricsPort);
                        app.Run(context => context.Response.WriteAsync("app"));
                    }))
                .StartAsync(TestContext.Current.CancellationToken);
            using var client = host.GetTestClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("X-Local-Port", localPort.ToString(CultureInfo.InvariantCulture));

            using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

            Assert.Equal(expectedStatus, response.StatusCode);
            Assert.StartsWith(expectedBodyStart, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), System.StringComparison.Ordinal);
        }
    }
}
