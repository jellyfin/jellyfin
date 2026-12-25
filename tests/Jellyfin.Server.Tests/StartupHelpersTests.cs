using System;
using System.Collections.Generic;
using System.IO;
using Jellyfin.Server.Helpers;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Server.Tests;

public sealed class StartupHelpersTests : IDisposable
{
    private const string EnabledWithCertificate = "<EnableHttps>true</EnableHttps><CertificatePath>/certificate.pfx</CertificatePath><CertificatePassword>secret</CertificatePassword>";

    private readonly string _configPath = Directory.CreateTempSubdirectory("jellyfin-startup-helpers-").FullName;
    private readonly List<string> _warnings = [];

    public void Dispose()
        => Directory.Delete(_configPath, recursive: true);

    [Theory]
    [InlineData(EnabledWithCertificate, null)]
    [InlineData(EnabledWithCertificate, "http://*:8097")]
    public void WarnAboutUnusedHttpsSettings_HttpsWasInUse_LogsWarning(string settings, string? endpointUrl)
    {
        WarnAboutUnusedHttpsSettings($"<NetworkConfiguration>{settings}</NetworkConfiguration>", endpointUrl);

        var warning = Assert.Single(_warnings);
        Assert.Contains("/certificate.pfx", warning, StringComparison.Ordinal);
        Assert.Contains(Path.Join(_configPath, "appsettings.json"), warning, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", warning, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("<EnableHttps>false</EnableHttps><CertificatePath>/certificate.pfx</CertificatePath>", null)]
    [InlineData("<EnableHttps>true</EnableHttps><CertificatePath />", null)]
    [InlineData(EnabledWithCertificate, "https://*:8920")]
    public void WarnAboutUnusedHttpsSettings_NothingToMove_LogsNoWarning(string settings, string? endpointUrl)
    {
        WarnAboutUnusedHttpsSettings($"<NetworkConfiguration>{settings}</NetworkConfiguration>", endpointUrl);

        Assert.Empty(_warnings);
    }

    [Fact]
    public void WarnAboutUnusedHttpsSettings_NoNetworkConfiguration_LogsNoWarning()
    {
        WarnAboutUnusedHttpsSettings(null, null);

        Assert.Empty(_warnings);
    }

    [Fact]
    public void WarnAboutUnusedHttpsSettings_UnreadableNetworkConfiguration_DoesNotThrow()
    {
        WarnAboutUnusedHttpsSettings("<NetworkConfiguration>", null);

        Assert.Single(_warnings);
    }

    private void WarnAboutUnusedHttpsSettings(string? networkXml, string? endpointUrl)
    {
        if (networkXml is not null)
        {
            File.WriteAllText(Path.Join(_configPath, "network.xml"), networkXml);
        }

        var startupConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Kestrel:Endpoints:Test:Url"] = endpointUrl })
            .Build();
        var logger = new Mock<ILogger>();
        logger.Setup(l => l.Log(LogLevel.Warning, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()))
            .Callback(new InvocationAction(invocation => _warnings.Add(invocation.Arguments[2].ToString()!)));

        StartupHelpers.WarnAboutUnusedHttpsSettings(
            logger.Object,
            Mock.Of<IApplicationPaths>(p => p.ConfigurationDirectoryPath == _configPath),
            startupConfig);
    }
}
