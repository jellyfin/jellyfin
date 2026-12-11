using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.DbConfiguration;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Locking;
using Jellyfin.Database.Providers.Sqlite;
using Jellyfin.Server.Implementations.Tests.Item;
using MediaBrowser.Common.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Data;

/// <summary>
/// Verifies <see cref="JellyfinDbFunctions"/>: the default translation on SQLite, and that a provider's own
/// translation replaces it.
/// </summary>
public sealed class JellyfinDbFunctionsTests : SqliteDbTestFixture
{
    public JellyfinDbFunctionsTests()
    {
        using var context = CreateDbContext();
        context.ActivityLogs.AddRange(
            new ActivityLog("Movie Night", "SessionStarted", Guid.NewGuid()),
            new ActivityLog("movie night recap", "SessionEnded", Guid.NewGuid()),
            new ActivityLog("Unrelated", "SessionStarted", Guid.NewGuid()));
        context.SaveChanges();
    }

    [Theory]
    [InlineData("%movie%")]
    [InlineData("%MOVIE NIGHT%")]
    [InlineData("%Movie_Night%")]
    public void ILike_Sqlite_IgnoresCase(string pattern)
    {
        using var context = CreateDbContext();

        var names = context.ActivityLogs
            .Where(e => JellyfinDbFunctions.ILike(e.Name, pattern))
            .Select(e => e.Name)
            .OrderBy(e => e)
            .ToList();

        Assert.Equal(["Movie Night", "movie night recap"], names);
    }

    [Fact]
    public void ILike_NullValue_DoesNotMatch()
    {
        using var context = CreateDbContext();

        Assert.Equal(0, context.ActivityLogs.Count(e => JellyfinDbFunctions.ILike(e.Overview, "%")));
    }

    [Fact]
    public void ILike_Sqlite_TranslatesToLike()
    {
        using var context = CreateDbContext();

        var sql = context.ActivityLogs.Where(e => JellyfinDbFunctions.ILike(e.Name, "%movie%")).ToQueryString();

        Assert.Contains(" LIKE ", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void ILike_ProviderTranslation_ReplacesDefault()
    {
        // Models are cached per service provider, so this context needs its own to build a model with the custom translation.
        var options = new DbContextOptionsBuilder<JellyfinDbContext>()
            .UseSqlite("Data Source=:memory:")
            .EnableServiceProviderCaching(false)
            .Options;
        using var context = new JellyfinDbContext(
            options,
            NullLogger<JellyfinDbContext>.Instance,
            new CustomILikeProvider(),
            new NoLockBehavior(NullLogger<NoLockBehavior>.Instance));

        var sql = context.ActivityLogs.Where(e => JellyfinDbFunctions.ILike(e.Name, "%movie%")).ToQueryString();

        Assert.Contains("custom_ilike(", sql, StringComparison.Ordinal);
        Assert.DoesNotContain(" LIKE ", sql, StringComparison.Ordinal);
    }

    /// <summary>
    /// A provider that maps <see cref="JellyfinDbFunctions.ILike"/> to its own SQL, the way a PostgreSQL provider maps it to ILIKE.
    /// Everything else comes from the SQLite provider.
    /// </summary>
    private sealed class CustomILikeProvider : IJellyfinDatabaseProvider
    {
        private readonly SqliteDatabaseProvider _inner = new(Mock.Of<IApplicationPaths>(), NullLogger<SqliteDatabaseProvider>.Instance);

        public IDbContextFactory<JellyfinDbContext>? DbContextFactory { get; set; }

        public void Initialise(DbContextOptionsBuilder options, DatabaseConfigurationOptions databaseConfiguration)
            => _inner.Initialise(options, databaseConfiguration);

        public void OnModelCreating(ModelBuilder modelBuilder)
        {
            _inner.OnModelCreating(modelBuilder);
            modelBuilder.HasDbFunction(JellyfinDbFunctions.ILikeMethod)
                .HasTranslation(args => new SqlFunctionExpression(
                    "custom_ilike",
                    args,
                    nullable: true,
                    argumentsPropagateNullability: [true, true],
                    typeof(bool),
                    null));
        }

        public void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
            => _inner.ConfigureConventions(configurationBuilder);

        public Task RunScheduledOptimisation(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RunShutdownTask(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<string> MigrationBackupFast(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task RestoreBackupFast(string key, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task DeleteBackup(string key) => throw new NotSupportedException();

        public Task PurgeDatabase(JellyfinDbContext dbContext, IEnumerable<string>? tableNames) => throw new NotSupportedException();
    }
}
