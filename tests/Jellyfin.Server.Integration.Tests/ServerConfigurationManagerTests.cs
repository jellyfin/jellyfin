using System;
using System.IO;
using System.Text.Json.Nodes;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Model.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

#pragma warning disable CS0618 // The obsolete configuration manager still has to work for plugins.

namespace Jellyfin.Server.Integration.Tests;

/// <summary>
/// Covers plugins that save settings with the obsolete configuration manager while the server uses the options.
/// </summary>
public sealed class ServerConfigurationManagerTests : IClassFixture<JellyfinApplicationFactory>
{
    private readonly JellyfinApplicationFactory _factory;

    /// <summary>
    /// Initializes a new instance of the <see cref="ServerConfigurationManagerTests"/> class.
    /// </summary>
    /// <param name="factory">The application factory.</param>
    public ServerConfigurationManagerTests(JellyfinApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public void SaveConfiguration_SystemSettingsChangedByServer_KeepsNewerSettings()
    {
        var manager = _factory.Services.GetRequiredService<IServerConfigurationManager>();
        Assert.True(manager.Configuration.QuickConnectAvailable);
        _factory.Services.GetRequiredService<IWritableOptions<ServerConfiguration>>().Update(c => c.QuickConnectAvailable = false);

        manager.Configuration.ServerName = "Set by plugin";
        manager.SaveConfiguration();

        var saved = ReadSettings("system.json", nameof(ServerConfiguration));
        Assert.Equal("Set by plugin", (string?)saved[nameof(ServerConfiguration.ServerName)]);
        Assert.False((bool?)saved[nameof(ServerConfiguration.QuickConnectAvailable)]);
    }

    [Fact]
    public void SaveConfiguration_NamedSettingsChangedByServer_KeepsNewerSettings()
    {
        var manager = _factory.Services.GetRequiredService<IServerConfigurationManager>();
        Assert.False(((EncodingOptions)manager.GetConfiguration("encoding")).EnableThrottling);
        _factory.Services.GetRequiredService<IWritableOptions<EncodingOptions>>().Update(c => c.EnableThrottling = true);

        var encoding = (EncodingOptions)manager.GetConfiguration("encoding");
        encoding.EncodingThreadCount = 3;
        manager.SaveConfiguration("encoding", encoding);

        var saved = ReadSettings("encoding.json", nameof(EncodingOptions));
        Assert.Equal(3, (int?)saved[nameof(EncodingOptions.EncodingThreadCount)]);
        Assert.True((bool?)saved[nameof(EncodingOptions.EnableThrottling)]);
    }

    [Fact]
    public void SaveConfiguration_ByPlugin_ReachesOptionsImmediately()
    {
        var manager = _factory.Services.GetRequiredService<IServerConfigurationManager>();
        var options = _factory.Services.GetRequiredService<IWritableOptions<ServerConfiguration>>();

        manager.Configuration.PreferredMetadataLanguage = "de";
        manager.SaveConfiguration();

        Assert.Equal("de", options.Value.PreferredMetadataLanguage);
    }

    [Fact]
    public void SaveConfiguration_NewEncoderAppPath_IsRejected()
    {
        const string NewPath = "/some/other/program";
        var manager = _factory.Services.GetRequiredService<IServerConfigurationManager>();
        var options = _factory.Services.GetRequiredService<IWritableOptions<EncodingOptions>>();

        var encoding = (EncodingOptions)manager.GetConfiguration("encoding");
        encoding.EncoderAppPath = NewPath;

        Assert.Throws<InvalidOperationException>(() => manager.SaveConfiguration("encoding", encoding));
        Assert.NotEqual(NewPath, options.Value.EncoderAppPath);
    }

    [Fact]
    public void SaveConfiguration_MissingCertificate_IsRejected()
    {
        var manager = _factory.Services.GetRequiredService<IServerConfigurationManager>();
        var options = _factory.Services.GetRequiredService<IWritableOptions<NetworkConfiguration>>();
        var missingPath = Path.Combine(manager.ApplicationPaths.ProgramDataPath, "missing.pfx");

        var network = (NetworkConfiguration)manager.GetConfiguration("network");
        network.CertificatePath = missingPath;

        Assert.Throws<FileNotFoundException>(() => manager.SaveConfiguration("network", network));
        Assert.NotEqual(missingPath, options.Value.CertificatePath);
    }

    [Fact]
    public void OptionsMonitor_SettingsSavedByServer_NotifiesListener()
    {
        var options = _factory.Services.GetRequiredService<IWritableOptions<ServerConfiguration>>();
        string? observed = null;
        using var registration = _factory.Services.GetRequiredService<IOptionsMonitor<ServerConfiguration>>().OnChange(c => observed = c.MetadataCountryCode);

        options.Update(c => c.MetadataCountryCode = "CH");

        Assert.Equal("CH", observed);
    }

    [Fact]
    public void ReplaceConfiguration_MissingMetadataPath_IsRejected()
    {
        var manager = _factory.Services.GetRequiredService<IServerConfigurationManager>();
        var missingPath = Path.Combine(manager.ApplicationPaths.ProgramDataPath, "missing");

        Assert.Throws<DirectoryNotFoundException>(() => manager.ReplaceConfiguration(new ServerConfiguration { MetadataPath = missingPath }));

        Assert.NotEqual(missingPath, manager.Configuration.MetadataPath);
    }

    [Fact]
    public void Reload_UnusablePathInFile_DoesNotThrow()
    {
        var paths = _factory.Services.GetRequiredService<IApplicationPaths>();
        var configuration = (IConfigurationRoot)_factory.Services.GetRequiredService<IConfiguration>();
        var settingsFile = Path.Combine(paths.ConfigurationDirectoryPath, "system.json");
        _factory.Services.GetRequiredService<IWritableOptions<ServerConfiguration>>().Update(_ => { });
        var original = File.ReadAllText(settingsFile);

        try
        {
            // A folder can't be created below a file.
            var settings = JsonNode.Parse(original)!;
            settings[nameof(ServerConfiguration)]![nameof(ServerConfiguration.MetadataPath)] = Path.Combine(settingsFile, "metadata");
            File.WriteAllText(settingsFile, settings.ToJsonString());

            Assert.Null(Record.Exception(configuration.Reload));
        }
        finally
        {
            File.WriteAllText(settingsFile, original);
            configuration.Reload();
        }
    }

    private JsonNode ReadSettings(string fileName, string sectionKey)
    {
        var directory = _factory.Services.GetRequiredService<IApplicationPaths>().ConfigurationDirectoryPath;
        return JsonNode.Parse(File.ReadAllText(Path.Combine(directory, fileName)))![sectionKey]!;
    }
}
