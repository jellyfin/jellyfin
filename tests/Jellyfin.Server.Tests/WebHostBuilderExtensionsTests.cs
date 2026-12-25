using System.Collections.Generic;
using System.Net;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Model.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;
using WebHostBuilderExtensions = Jellyfin.Server.Extensions.WebHostBuilderExtensions;

namespace Jellyfin.Server.Tests;

public class WebHostBuilderExtensionsTests
{
    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public void SetupJellyfinWebServer_AnyEnvironment_OnlyListensOnHttpPort(string environment)
    {
        var ports = new List<int>();
        using var host = new HostBuilder()
            .UseEnvironment(environment)
            .ConfigureWebHost(builder => builder
                .UseKestrel(options =>
                {
                    // Also sees an endpoint that is dropped afterwards because there is no development certificate.
                    options.ConfigureEndpointDefaults(endpoint => ports.Add(endpoint.IPEndPoint!.Port));
                    WebHostBuilderExtensions.SetupJellyfinWebServer(
                        [new IPData(IPAddress.Loopback, null)],
                        8096,
                        new ConfigurationBuilder().Build(),
                        Mock.Of<IApplicationPaths>(),
                        NullLogger.Instance,
                        options);
                })
                .Configure(_ => { }))
            .Build();

        _ = host.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value;

        Assert.Equal([8096], ports);
    }
}
