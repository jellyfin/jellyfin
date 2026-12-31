using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.DbConfiguration;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Locking;
using Jellyfin.Database.Providers.Sqlite;
using MediaBrowser.Common.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Data;

/// <summary>
/// While a scan runs, SQLite checkpoints less often, and once when the last scan has ended.
/// </summary>
public sealed class SqliteBulkWriteTests : IDisposable
{
    private const long DefaultAutoCheckpoint = 1_000;
    private const long BulkAutoCheckpoint = 10_000;

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "jellyfin-bulk-" + Guid.NewGuid().ToString("N"));
    private readonly string _path;

    public SqliteBulkWriteTests()
    {
        Directory.CreateDirectory(_folder);
        _path = Path.Combine(_folder, "jellyfin.db");
    }

    [Fact]
    public async Task BulkWrites_CheckpointLessOften_UntilTheyEnd()
    {
        var provider = CreateProvider();
        Assert.Equal(DefaultAutoCheckpoint, ReadAutoCheckpoint(provider));

        provider.BeginBulkWrites();
        Assert.Equal(BulkAutoCheckpoint, ReadAutoCheckpoint(provider));

        await provider.EndBulkWritesAsync();
        Assert.Equal(DefaultAutoCheckpoint, ReadAutoCheckpoint(provider));
    }

    [Fact]
    public async Task EndWithoutBegin_IsIgnored()
    {
        var provider = CreateProvider();

        await provider.EndBulkWritesAsync();
        provider.BeginBulkWrites();

        Assert.Equal(BulkAutoCheckpoint, ReadAutoCheckpoint(provider));
    }

    [Fact]
    public void AutoCheckpointOfTheUser_IsKept()
    {
        var provider = CreateProvider(new CustomDatabaseOption { Key = "#PRAGMA:wal_autocheckpoint", Value = "500" });
        Assert.Equal(500, ReadAutoCheckpoint(provider));

        provider.BeginBulkWrites();

        Assert.Equal(500, ReadAutoCheckpoint(provider));
    }

    [Fact]
    public async Task EndOfBulkWrites_Checkpoints()
    {
        var provider = CreateProvider();
        provider.BeginBulkWrites();
        using (var context = provider.DbContextFactory!.CreateDbContext())
        {
            context.BaseItems.AddRange(Enumerable.Range(0, 500).Select(i => new BaseItemEntity
            {
                Id = Guid.NewGuid(),
                Type = "MediaBrowser.Controller.Entities.Movies.Movie",
                Name = "Movie " + i,
                Path = "/media/movies/Movie " + i + ".mkv"
            }));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var sizeBefore = new FileInfo(_path).Length;
        await provider.EndBulkWritesAsync();

        Assert.True(new FileInfo(_path).Length > sizeBefore, "The items were not moved from the write-ahead log into the database.");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, true);
    }

    private static long ReadAutoCheckpoint(SqliteDatabaseProvider provider)
    {
        using var context = provider.DbContextFactory!.CreateDbContext();
        context.Database.OpenConnection();
        using var command = context.Database.GetDbConnection().CreateCommand();
        command.CommandText = "PRAGMA wal_autocheckpoint";
        return (long)command.ExecuteScalar()!;
    }

    private SqliteDatabaseProvider CreateProvider(params CustomDatabaseOption[] options)
    {
        var provider = new SqliteDatabaseProvider(Mock.Of<IApplicationPaths>(), NullLogger<SqliteDatabaseProvider>.Instance);
        var configuration = new DatabaseConfigurationOptions
        {
            DatabaseType = "Jellyfin-SQLite",
            CustomProviderOptions = new CustomDatabaseOptions
            {
                PluginName = string.Empty,
                PluginAssembly = string.Empty,
                ConnectionString = string.Empty,
                Options =
                [
                    new CustomDatabaseOption { Key = "path", Value = _path },
                    new CustomDatabaseOption { Key = "#PRAGMA:journal_mode", Value = "WAL" },
                    .. options
                ]
            }
        };

        var builder = new DbContextOptionsBuilder<JellyfinDbContext>();
        provider.Initialise(builder, configuration);
        var factory = new Mock<IDbContextFactory<JellyfinDbContext>>();
        factory.Setup(f => f.CreateDbContext()).Returns(() => new JellyfinDbContext(
            builder.Options,
            NullLogger<JellyfinDbContext>.Instance,
            provider,
            new NoLockBehavior(NullLogger<NoLockBehavior>.Instance)));
        provider.DbContextFactory = factory.Object;

        using var context = factory.Object.CreateDbContext();
        context.Database.EnsureCreated();
        return provider;
    }
}
