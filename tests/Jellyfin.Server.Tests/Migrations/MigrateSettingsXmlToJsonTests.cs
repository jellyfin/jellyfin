using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Emby.Server.Implementations;
using Emby.Server.Implementations.Configuration;
using Emby.Server.Implementations.Serialization;
using Jellyfin.Server.Configuration;
using Jellyfin.Server.Migrations;
using Jellyfin.Server.Migrations.PreStartupRoutines;
using Jellyfin.Server.Migrations.Stages;
using MediaBrowser.Model.LiveTv;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Server.Tests.Migrations;

public sealed class MigrateSettingsXmlToJsonTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("jellyfin-migration-test-").FullName;

    [Fact]
    public async Task PerformAsync_WithoutXmlFiles_WritesDefaults()
    {
        var paths = new ServerApplicationPaths(_directory, _directory, _directory, _directory, _directory);

        await new MigrateSettingsXmlToJson(paths, NullLoggerFactory.Instance).PerformAsync(TestContext.Current.CancellationToken);

        Assert.True(File.Exists(Path.Combine(_directory, "metadata.json")));
        Assert.Empty(Directory.GetFiles(_directory, "*.backup"));
    }

    [Fact]
    public async Task PerformAsync_ListsInsideListEntries_KeepConfiguredValues()
    {
        var paths = new ServerApplicationPaths(_directory, _directory, _directory, _directory, _directory);
        var liveTv = new LiveTvOptions { ListingProviders = [new ListingsProviderInfo { NewsCategories = ["news"], MovieCategories = [] }] };
        new MyXmlSerializer().SerializeToFile(liveTv, Path.Combine(_directory, "livetv.xml"));

        await new MigrateSettingsXmlToJson(paths, NullLoggerFactory.Instance).PerformAsync(TestContext.Current.CancellationToken);

        var migrated = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(_directory, JellyfinConfigurationConstants.LiveTvJsonFile))
            .Build()
            .GetSection(JellyfinConfigurationConstants.LiveTvOptionsKey)
            .GetOptions<LiveTvOptions>();
        var provider = Assert.Single(migrated.ListingProviders);
        Assert.Equal(["news"], provider.NewsCategories);
        Assert.Empty(provider.MovieCategories);
    }

    [Fact]
    public void Migration_RunsAfterEveryOtherPreInitialisationMigration()
    {
        // The other migrations of this stage edit the XML files, which this one replaces.
        var last = typeof(MigrateSettingsXmlToJson).Assembly.GetTypes()
            .Select(type => (Type: type, Metadata: type.GetCustomAttribute<JellyfinMigrationAttribute>()))
            .Where(e => e.Metadata?.Stage == JellyfinMigrationStageTypes.PreInitialisation)
            .MaxBy(e => e.Metadata!.Order);

        Assert.Equal(typeof(MigrateSettingsXmlToJson), last.Type);
    }

    public void Dispose()
    {
        Directory.Delete(_directory, true);
    }
}
