using System;
using System.IO;
using Jellyfin.Server.Configuration;
using Jellyfin.Server.Extensions;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Model.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Jellyfin.Server.Tests;

public sealed class WritableOptionsTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("jellyfin-options-test-").FullName;
    private readonly ServiceProvider _services;
    private readonly IWritableOptions<ServerConfiguration> _options;

    public WritableOptionsTests()
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(_directory)
            .AddJsonFile(JellyfinConfigurationConstants.SystemJsonFile, optional: true, reloadOnChange: false)
            .Build();
        _services = new ServiceCollection()
            .AddSingleton<IConfiguration>(configuration)
            .AddJellyfinOptions(configuration, _directory)
            .BuildServiceProvider();
        _options = _services.GetRequiredService<IWritableOptions<ServerConfiguration>>();
    }

    [Fact]
    public void Update_WithoutChanges_DoesNotGrowLists()
    {
        var defaults = new ServerConfiguration();

        _options.Update(_ => { });
        _options.Update(_ => { });

        Assert.Equal(defaults.SortRemoveWords, _options.Value.SortRemoveWords);
        Assert.Equal(defaults.MetadataOptions.Length, _options.Value.MetadataOptions.Length);
        Assert.Equal(defaults.TrickplayOptions.WidthResolutions, _options.Value.TrickplayOptions.WidthResolutions);
    }

    [Theory]
    [InlineData("https://example.org")]
    [InlineData]
    public void Update_DefaultRemovedFromList_StaysRemoved(params string[] corsHosts)
    {
        _options.Update(c => c.CorsHosts = corsHosts);

        Assert.Equal(corsHosts, _options.Value.CorsHosts);
    }

    [Fact]
    public void Update_IOptionsAlreadyRead_ReturnsNewValue()
    {
        var options = _services.GetRequiredService<IOptions<ServerConfiguration>>();
        Assert.True(options.Value.QuickConnectAvailable);

        _options.Update(c => c.QuickConnectAvailable = false);

        Assert.False(options.Value.QuickConnectAvailable);
    }

    public void Dispose()
    {
        _services.Dispose();
        Directory.Delete(_directory, true);
    }
}
