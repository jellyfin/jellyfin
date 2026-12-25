using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading.Tasks;
using Emby.Server.Implementations;
using MediaBrowser.Model.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using WebHostBuilderExtensions = Jellyfin.Server.Extensions.WebHostBuilderExtensions;

namespace Jellyfin.Server.Tests;

public class ProgramConfigurationTests
{
    [Fact]
    public void CreateAppConfiguration_LoadsValuesFromAppsettingsJson()
    {
        var rootPath = Path.Combine(Path.GetTempPath(), "jellyfin-program-config-tests", Guid.NewGuid().ToString("N"));
        var configPath = Path.Combine(rootPath, "config");
        var logsPath = Path.Combine(rootPath, "logs");
        var cachePath = Path.Combine(rootPath, "cache");
        var webPath = Path.Combine(rootPath, "web");

        Directory.CreateDirectory(configPath);
        Directory.CreateDirectory(logsPath);
        Directory.CreateDirectory(cachePath);
        Directory.CreateDirectory(webPath);

        try
        {
            var appsettingsPath = Path.Combine(configPath, Program.JellyfinConfigFileDefault);
            var loggingConfigPath = Path.Combine(configPath, Program.LoggingConfigFileDefault);
            File.WriteAllText(appsettingsPath, "{ \"PublishedServerUrl\": \"http://example.test:1234\" }");
            File.WriteAllText(loggingConfigPath, "{}");

            var appPaths = new ServerApplicationPaths(rootPath, logsPath, configPath, cachePath, webPath);
            IConfiguration config = Program.CreateAppConfiguration(new StartupOptions(), appPaths);

            Assert.Equal("http://example.test:1234", config["PublishedServerUrl"]);
        }
        finally
        {
            if (Directory.Exists(rootPath))
            {
                Directory.Delete(rootPath, recursive: true);
            }
        }
    }

    [Fact]
    public async Task CreateAppConfiguration_HttpsEndpointInAppsettingsJson_IsBoundNextToHttpPort()
    {
        const string CertificatePassword = "password";
        var cancellationToken = TestContext.Current.CancellationToken;
        var rootPath = Directory.CreateTempSubdirectory("jellyfin-kestrel-endpoint-").FullName;

        try
        {
            var certificatePath = Path.Combine(rootPath, "certificate.pfx");
            string thumbprint;
            using (var key = RSA.Create(2048))
            {
                var certificateRequest = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                using var certificate = certificateRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
                thumbprint = certificate.Thumbprint;
                await File.WriteAllBytesAsync(certificatePath, certificate.Export(X509ContentType.Pfx, CertificatePassword), cancellationToken);
            }

            var endpoint = new { Url = "https://127.0.0.1:0", Certificate = new { Path = certificatePath, Password = CertificatePassword } };
            await File.WriteAllTextAsync(
                Path.Combine(rootPath, Program.JellyfinConfigFileDefault),
                JsonSerializer.Serialize(new { Kestrel = new { Endpoints = new { Https = endpoint } } }),
                cancellationToken);
            await File.WriteAllTextAsync(Path.Combine(rootPath, Program.LoggingConfigFileDefault), "{}", cancellationToken);

            var appPaths = new ServerApplicationPaths(rootPath, rootPath, rootPath, rootPath, rootPath);
            var config = Program.CreateAppConfiguration(new StartupOptions(), appPaths);

            // Set up like in Program, which cannot be started from a test.
            using var host = Host.CreateDefaultBuilder()
                .ConfigureWebHostDefaults(builder => builder
                    .UseKestrel(options => WebHostBuilderExtensions.SetupJellyfinWebServer(
                        [new IPData(IPAddress.Loopback, null)],
                        0,
                        config,
                        appPaths,
                        NullLogger.Instance,
                        options))
                    .Configure(app => app.Run(context => context.Response.WriteAsync(context.Request.Scheme, context.RequestAborted))))
                .ConfigureAppConfiguration(builder => builder.AddConfiguration(config))
                .Build();
            await host.StartAsync(cancellationToken);

            var addresses = host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses;
            Assert.Equal(["http", "https"], addresses.Select(address => new Uri(address).Scheme).Order(StringComparer.Ordinal));

            using var handler = new HttpClientHandler
            {
                CheckCertificateRevocationList = true,
                ServerCertificateCustomValidationCallback = (_, certificate, _, _) => string.Equals(certificate?.Thumbprint, thumbprint, StringComparison.Ordinal)
            };
            using var client = new HttpClient(handler);
            foreach (var address in addresses)
            {
                Assert.Equal(new Uri(address).Scheme, await client.GetStringAsync(new Uri(address), cancellationToken));
            }

            await host.StopAsync(cancellationToken);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }
}
