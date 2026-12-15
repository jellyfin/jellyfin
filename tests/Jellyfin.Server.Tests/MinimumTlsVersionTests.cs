using System;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Net;
using MediaBrowser.Model.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;
using WebHostBuilderExtensions = Jellyfin.Server.Extensions.WebHostBuilderExtensions;

namespace Jellyfin.Server.Tests;

public class MinimumTlsVersionTests
{
    [Theory]
    [InlineData(TlsVersion.Default, SslProtocols.None)]
    [InlineData(TlsVersion.Tls12, SslProtocols.Tls12 | SslProtocols.Tls13)]
    [InlineData(TlsVersion.Tls13, SslProtocols.Tls13)]
    public void GetSslProtocols_MinimumTlsVersion_ReturnsAllowedProtocols(TlsVersion minimumTlsVersion, SslProtocols expected)
    {
        Assert.Equal(expected, WebHostBuilderExtensions.GetSslProtocols(minimumTlsVersion));
    }

    [Theory]
    [InlineData(TlsVersion.Default, SslProtocols.Tls12, true)]
    [InlineData(TlsVersion.Tls12, SslProtocols.Tls12, true)]
    [InlineData(TlsVersion.Tls13, SslProtocols.Tls12, false)]
    [InlineData(TlsVersion.Tls13, SslProtocols.Tls13, true)]
    public async Task SetupJellyfinWebServer_MinimumTlsVersion_RefusesOlderClients(TlsVersion minimumTlsVersion, SslProtocols clientProtocol, bool accepted)
    {
        Assert.SkipWhen(OperatingSystem.IsMacOS() && minimumTlsVersion == TlsVersion.Tls13, "SslStream does not support TLS 1.3 on macOS by default.");

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var startupConfig = new ConfigurationBuilder().Build();
        var addresses = new[] { new IPData(IPAddress.Loopback, null) };

        using var host = new HostBuilder()
            .ConfigureWebHost(webHostBuilder => webHostBuilder
                .UseKestrel((builderContext, options) => WebHostBuilderExtensions.SetupJellyfinWebServer(
                    addresses,
                    0,
                    0,
                    certificate,
                    minimumTlsVersion,
                    startupConfig,
                    Mock.Of<IApplicationPaths>(),
                    NullLogger.Instance,
                    builderContext,
                    options))
                .Configure(_ => { }))
            .Build();
        await host.StartAsync(TestContext.Current.CancellationToken);

        var httpsAddress = host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses
            .Single(a => a.StartsWith("https://", StringComparison.Ordinal));
        var port = new Uri(httpsAddress).Port;

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, TestContext.Current.CancellationToken);
        using var stream = new SslStream(client.GetStream(), false, (_, _, _, _) => true);
        var clientOptions = new SslClientAuthenticationOptions
        {
            TargetHost = "localhost",
            EnabledSslProtocols = clientProtocol
        };

        if (accepted)
        {
            await stream.AuthenticateAsClientAsync(clientOptions, TestContext.Current.CancellationToken);
            Assert.Equal(clientProtocol, stream.SslProtocol);
        }
        else
        {
            await Assert.ThrowsAnyAsync<Exception>(() => stream.AuthenticateAsClientAsync(clientOptions, TestContext.Current.CancellationToken));
        }

        await host.StopAsync(CancellationToken.None);
    }
}
