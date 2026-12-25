using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Emby.Server.Implementations;
using Jellyfin.Server.Migrations;
using Jellyfin.Server.Migrations.PreStartupRoutines;
using Jellyfin.Server.Migrations.Stages;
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
