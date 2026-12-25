using System;
using System.IO;
using Emby.Server.Implementations;
using Emby.Server.Implementations.Configuration;
using Emby.Server.Implementations.Serialization;
using MediaBrowser.Common.Net;
using MediaBrowser.Model.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

#pragma warning disable CS0618 // The obsolete configuration manager still has to work for plugins.

namespace Jellyfin.Server.Implementations.Tests.Configuration;

public sealed class ServerConfigurationManagerTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("jellyfin-configuration-test-").FullName;

    [Fact]
    public void SaveConfiguration_WithoutChanges_DoesNotGrowLists()
    {
        var manager = CreateManager();
        manager.SaveConfiguration();
        manager.SaveConfiguration("network", manager.GetConfiguration("network"));

        // A new instance has to read the files again.
        manager = CreateManager();

        Assert.Equal(new ServerConfiguration().SortRemoveWords, manager.Configuration.SortRemoveWords);
        var network = Assert.IsType<NetworkConfiguration>(manager.GetConfiguration("network"));
        Assert.Equal(new NetworkConfiguration().VirtualInterfaceNames, network.VirtualInterfaceNames);
    }

    public void Dispose()
    {
        Directory.Delete(_directory, true);
    }

    private ServerConfigurationManager CreateManager()
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(_directory)
            .AddJsonFile("system.json", optional: true, reloadOnChange: false)
            .AddJsonFile("network.json", optional: true, reloadOnChange: false)
            .Build();
        var paths = new ServerApplicationPaths(_directory, _directory, _directory, _directory, _directory);
        return new ServerConfigurationManager(paths, NullLoggerFactory.Instance, new MyXmlSerializer(), configuration);
    }
}
