using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Emby.Server.Implementations;
using Emby.Server.Implementations.Configuration;
using Emby.Server.Implementations.Serialization;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.DbConfiguration;
using Jellyfin.Server.Configuration;
using Jellyfin.Server.Helpers;
using Jellyfin.Server.Implementations.Extensions;
using Jellyfin.Server.Migrations;
using Jellyfin.Server.Migrations.PreStartupRoutines;
using Jellyfin.Server.ServerSetupApp;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Net;
using MediaBrowser.Model.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Jellyfin.Server.Tests.Migrations;

/// <summary>
/// Covers how the migration service treats the database of a server that has been set up before.
/// </summary>
public sealed class JellyfinMigrationServiceTests : IDisposable
{
    private readonly string _root;
    private readonly ServerApplicationPaths _paths;
    private readonly List<ServiceProvider> _serviceProviders = [];

    public JellyfinMigrationServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "jellyfin-migration-service-tests", Guid.NewGuid().ToString("N"));
        _paths = new ServerApplicationPaths(
            Path.Combine(_root, "data"),
            Path.Combine(_root, "log"),
            Path.Combine(_root, "config"),
            Path.Combine(_root, "cache"),
            Path.Combine(_root, "web"));
        Directory.CreateDirectory(_paths.DataPath);
        Directory.CreateDirectory(_paths.LogDirectoryPath);
        Directory.CreateDirectory(_paths.ConfigurationDirectoryPath);
        Directory.CreateDirectory(_paths.CachePath);
    }

    private string DatabasePath => Path.Combine(_paths.DataPath, "jellyfin.db");

    [Fact]
    public async Task CheckFirstTimeRunOrMigration_SetUpServerWithoutDatabase_ThrowsWithoutCreatingIt()
    {
        WriteServerConfiguration(wizardCompleted: true);
        var service = CreateService();
        var systemConfiguration = await File.ReadAllBytesAsync(_paths.SystemConfigurationFilePath, TestContext.Current.CancellationToken);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => service.CheckFirstTimeRunOrMigration(_paths, new StartupOptions()));

        Assert.Contains("the database does not exist", exception.Message, StringComparison.Ordinal);
        Assert.Contains(_paths.SystemConfigurationFilePath, exception.Message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_paths.DataPath, "jellyfin.db*"));
        Assert.Equal(systemConfiguration, await File.ReadAllBytesAsync(_paths.SystemConfigurationFilePath, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CheckFirstTimeRunOrMigration_SetUpServerWithJsonConfigurationWithoutDatabase_Throws()
    {
        WriteServerConfiguration(wizardCompleted: true);
        var systemJsonPath = Path.Combine(_paths.ConfigurationDirectoryPath, JellyfinConfigurationConstants.SystemJsonFile);
        MigrateSettingsXmlToJson.Migrate<ServerConfiguration>(
            _paths.SystemConfigurationFilePath,
            systemJsonPath,
            JellyfinConfigurationConstants.ServerConfigurationKey,
            NullLogger.Instance);
        Assert.False(File.Exists(_paths.SystemConfigurationFilePath));
        var service = CreateService();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => service.CheckFirstTimeRunOrMigration(_paths, new StartupOptions()));

        Assert.Contains("the database does not exist", exception.Message, StringComparison.Ordinal);
        Assert.Contains(systemJsonPath, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckFirstTimeRunOrMigration_SetUpServerWithEmptyDatabaseFile_Throws()
    {
        WriteServerConfiguration(wizardCompleted: true);
        await File.WriteAllBytesAsync(DatabasePath, [], TestContext.Current.CancellationToken);
        var service = CreateService();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => service.CheckFirstTimeRunOrMigration(_paths, new StartupOptions()));

        Assert.Contains("the database has no migration history", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckFirstTimeRunOrMigration_SetUpServerWithEmptyHistory_Throws()
    {
        WriteServerConfiguration(wizardCompleted: true);
        var service = CreateService();
        await using (var context = await CreateDbContextAsync())
        {
            await context.GetService<IHistoryRepository>().CreateIfNotExistsAsync(TestContext.Current.CancellationToken);
        }

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => service.CheckFirstTimeRunOrMigration(_paths, new StartupOptions()));

        Assert.Contains("the migration history of the database is empty", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CheckFirstTimeRunOrMigration_SetUpServerWithHistory_Passes()
    {
        WriteServerConfiguration(wizardCompleted: false);
        await CreateService().CheckFirstTimeRunOrMigration(_paths, new StartupOptions());
        var applied = await GetAppliedMigrationIdsAsync();
        WriteServerConfiguration(wizardCompleted: true);

        await CreateService().CheckFirstTimeRunOrMigration(_paths, new StartupOptions());

        Assert.NotEmpty(applied);
        Assert.Equal(applied, await GetAppliedMigrationIdsAsync());
    }

    [Fact]
    public async Task CheckFirstTimeRunOrMigration_SeedSystemOnSetUpServerWithoutDatabase_SeedsCodeMigrations()
    {
        WriteServerConfiguration(wizardCompleted: true);

        await CreateService().CheckFirstTimeRunOrMigration(_paths, new StartupOptions { StartupMode = Configuration.StartupMode.SeedSystem });

        Assert.NotEmpty(await GetAppliedMigrationIdsAsync());
    }

    [Fact]
    public async Task CheckFirstTimeRunOrMigration_MigrateSystemOnSetUpServerWithoutDatabase_Passes()
    {
        WriteServerConfiguration(wizardCompleted: true);

        await CreateService().CheckFirstTimeRunOrMigration(_paths, new StartupOptions { StartupMode = Configuration.StartupMode.MigrateSystem });
    }

    [Fact]
    public async Task CheckFirstTimeRunOrMigration_RestoreArchiveOnSetUpServerWithoutDatabase_Passes()
    {
        WriteServerConfiguration(wizardCompleted: true);

        await CreateService().CheckFirstTimeRunOrMigration(_paths, new StartupOptions { RestoreArchive = Path.Combine(_root, "backup.zip") });
    }

    [Fact]
    public async Task ApplyStartupMigration_SettingsMigratedFromXml_AreInStartupConfiguration()
    {
        const int Port = 18097;

        await SetUpServerWithXmlSettingsAsync();
        new MyXmlSerializer().SerializeToFile(new NetworkConfiguration { InternalHttpPort = Port }, Path.Combine(_paths.ConfigurationDirectoryPath, "network.xml"));
        var startupConfig = Program.CreateAppConfiguration(new StartupOptions(), _paths);
        using var disposable = startupConfig as IDisposable;

        await Program.ApplyStartupMigrationAsync(_paths, startupConfig, new StartupOptions());

        // The server takes its ports and certificate from this configuration right after the migration.
        Assert.True(File.Exists(Path.Combine(_paths.ConfigurationDirectoryPath, JellyfinConfigurationConstants.NetworkJsonFile)));
        var network = startupConfig.GetSection(JellyfinConfigurationConstants.NetworkConfigurationKey).GetOptions<NetworkConfiguration>();
        Assert.Equal(Port, network.InternalHttpPort);
    }

    [Fact]
    public async Task ApplyStartupMigration_DatabaseSettingsInXml_AreMigrated()
    {
        await SetUpServerWithXmlSettingsAsync();
        WriteDatabaseXml(new DatabaseConfigurationOptions { DatabaseType = "Jellyfin-SQLite", LockingBehavior = DatabaseLockingBehaviorTypes.Optimistic });
        var startupConfig = Program.CreateAppConfiguration(new StartupOptions(), _paths);
        using var disposable = startupConfig as IDisposable;

        await Program.ApplyStartupMigrationAsync(_paths, startupConfig, new StartupOptions());

        var database = startupConfig.GetSection(JellyfinConfigurationConstants.DatabaseConfigurationKey).GetOptions<DatabaseConfigurationOptions>();
        Assert.Equal(DatabaseLockingBehaviorTypes.Optimistic, database.LockingBehavior);
    }

    [Fact]
    public async Task ApplyStartupMigration_CustomDatabaseInXml_DoesNotFallBackToSqlite()
    {
        const string PluginName = "MissingDatabasePlugin";

        // The SQLite database still exists, as it does after switching to another database.
        await SetUpServerWithXmlSettingsAsync();
        Directory.CreateDirectory(_paths.PluginsPath);
        WriteDatabaseXml(new DatabaseConfigurationOptions
        {
            DatabaseType = "PLUGIN_PROVIDER",
            CustomProviderOptions = new CustomDatabaseOptions { PluginName = PluginName, PluginAssembly = PluginName, ConnectionString = string.Empty }
        });
        var startupConfig = Program.CreateAppConfiguration(new StartupOptions(), _paths);
        using var disposable = startupConfig as IDisposable;

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => Program.ApplyStartupMigrationAsync(_paths, startupConfig, new StartupOptions()));

        Assert.Contains(PluginName, exception.Message, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        foreach (var serviceProvider in _serviceProviders)
        {
            serviceProvider.Dispose();
        }

        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
            // Best effort, a locked file must not fail the test.
        }
    }

    private void WriteServerConfiguration(bool wizardCompleted)
    {
        new MyXmlSerializer().SerializeToFile(new ServerConfiguration { IsStartupWizardCompleted = wizardCompleted }, _paths.SystemConfigurationFilePath);
    }

    private void WriteDatabaseXml(DatabaseConfigurationOptions options)
        => new MyXmlSerializer().SerializeToFile(options, Path.Combine(_paths.ConfigurationDirectoryPath, "database.xml"));

    /// <summary>
    /// Creates a server that has been set up before, but still has its settings in XML files.
    /// </summary>
    private async Task SetUpServerWithXmlSettingsAsync()
    {
        WriteServerConfiguration(wizardCompleted: false);
        await CreateService().CheckFirstTimeRunOrMigration(_paths, new StartupOptions());
        await using (var context = await CreateDbContextAsync())
        {
            var removed = await context.Database.ExecuteSqlRawAsync(
                "DELETE FROM __EFMigrationsHistory WHERE MigrationId LIKE '%MigrateSettingsXmlToJson'",
                TestContext.Current.CancellationToken);
            Assert.Equal(1, removed);
        }

        File.Delete(Path.Combine(_paths.ConfigurationDirectoryPath, JellyfinConfigurationConstants.DatabaseJsonFile));
        WriteServerConfiguration(wizardCompleted: true);
        await StartupHelpers.InitLoggingConfigFile(_paths);
    }

    private JellyfinMigrationService CreateService()
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(_paths.ConfigurationDirectoryPath)
            .AddJsonFile(JellyfinConfigurationConstants.DatabaseJsonFile, optional: true)
            .Build();
        var serviceProvider = new ServiceCollection()
            .AddLogging()
            .Configure<DatabaseConfigurationOptions>(configuration.GetSection(JellyfinConfigurationConstants.DatabaseConfigurationKey))
            .AddSingleton<IWritableOptions<DatabaseConfigurationOptions>>(sp =>
                new WritableOptions<DatabaseConfigurationOptions>(
                    sp.GetRequiredService<IOptionsMonitor<DatabaseConfigurationOptions>>(),
                    configuration,
                    JellyfinConfigurationConstants.DatabaseConfigurationKey,
                    Path.Combine(_paths.ConfigurationDirectoryPath, JellyfinConfigurationConstants.DatabaseJsonFile)))
            .AddJellyfinDbContext(configuration, _paths)
            .AddSingleton<IApplicationPaths>(_paths)
            .RegisterStartupLogger()
            .BuildServiceProvider();
        _serviceProviders.Add(serviceProvider);

        var factory = serviceProvider.GetRequiredService<IDbContextFactory<JellyfinDbContext>>();
        serviceProvider.GetRequiredService<IJellyfinDatabaseProvider>().DbContextFactory = factory;
        return ActivatorUtilities.CreateInstance<JellyfinMigrationService>(serviceProvider);
    }

    private async Task<JellyfinDbContext> CreateDbContextAsync()
    {
        var factory = _serviceProviders[^1].GetRequiredService<IDbContextFactory<JellyfinDbContext>>();
        return await factory.CreateDbContextAsync(TestContext.Current.CancellationToken);
    }

    private async Task<string[]> GetAppliedMigrationIdsAsync()
    {
        await using var context = await CreateDbContextAsync();
        var applied = await context.Database.GetAppliedMigrationsAsync(TestContext.Current.CancellationToken);
        return applied.Order(StringComparer.Ordinal).ToArray();
    }
}
