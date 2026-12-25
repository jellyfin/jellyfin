using System;
using System.Collections.Generic;
using System.IO;
using Emby.Server.Implementations;
using Emby.Server.Implementations.Serialization;
using Jellyfin.Server.ServerSetupApp;
using MediaBrowser.Common.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Server.Tests.ServerSetupApp;

public sealed class SetupServerTests : IDisposable
{
    private const string PortKey = "NetworkConfiguration:InternalHttpPort";

    private readonly string _directory = Directory.CreateTempSubdirectory("jellyfin-setup-server-test-").FullName;

    private string XmlPath => Path.Combine(_directory, "network.xml");

    [Fact]
    public void LoadNetworkConfiguration_BeforeXmlMigration_UsesXml()
    {
        WriteXml(new NetworkConfiguration { InternalHttpPort = 18097, LocalNetworkAddresses = ["127.0.0.1"] });

        var config = LoadNetworkConfiguration([]);

        Assert.Equal(18097, config.InternalHttpPort);
        Assert.Equal(["127.0.0.1"], config.LocalNetworkAddresses);
    }

    [Fact]
    public void LoadNetworkConfiguration_BeforeXmlMigration_ConfigurationOverridesXml()
    {
        WriteXml(new NetworkConfiguration { InternalHttpPort = 18097 });

        var config = LoadNetworkConfiguration(new() { [PortKey] = "18098" });

        Assert.Equal(18098, config.InternalHttpPort);
    }

    [Fact]
    public void LoadNetworkConfiguration_AfterXmlMigration_IgnoresXml()
    {
        WriteXml(new NetworkConfiguration { InternalHttpPort = 18097, LocalNetworkAddresses = ["127.0.0.1"] });
        File.WriteAllText(Path.Combine(_directory, "network.json"), "{}");

        var config = LoadNetworkConfiguration(new() { [PortKey] = "18098" });

        Assert.Equal(18098, config.InternalHttpPort);
        Assert.Empty(config.LocalNetworkAddresses);
    }

    [Fact]
    public void LoadNetworkConfiguration_UnreadableXml_UsesDefaults()
    {
        File.WriteAllText(XmlPath, "<NetworkConfiguration>");

        Assert.Equal(NetworkConfiguration.DefaultHttpPort, LoadNetworkConfiguration([]).InternalHttpPort);
    }

    public void Dispose()
    {
        Directory.Delete(_directory, true);
    }

    private void WriteXml(NetworkConfiguration config)
        => new MyXmlSerializer().SerializeToFile(config, XmlPath);

    private NetworkConfiguration LoadNetworkConfiguration(Dictionary<string, string?> configuration)
    {
        var paths = new ServerApplicationPaths(_directory, _directory, _directory, _directory, _directory);
        using var setupServer = new SetupServer(
            () => null,
            paths,
            () => null,
            NullLoggerFactory.Instance,
            new ConfigurationBuilder().AddInMemoryCollection(configuration).Build());
        return setupServer.LoadNetworkConfiguration();
    }
}
