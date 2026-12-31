using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using Jellyfin.Database.Implementations.Locking;
using Jellyfin.Database.Providers.Sqlite;
using Jellyfin.Server.Migrations;
using Jellyfin.Server.Migrations.Routines;
using Jellyfin.Server.Migrations.Stages;
using Jellyfin.Server.ServerSetupApp;
using MediaBrowser.Common.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Tests.Migrations;

public sealed class TrimUsernameWhitespaceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<JellyfinDbContext> _dbOptions;
    private readonly CapturingLogger _logs = new();

    public TrimUsernameWhitespaceTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        _dbOptions = new DbContextOptionsBuilder<JellyfinDbContext>()
            .UseSqlite(_connection)
            .Options;

        using var context = CreateDbContext();
        context.Database.EnsureCreated();
    }

    public void Dispose() => _connection.Dispose();

    [Fact]
    public async Task Perform_LeadingAndTrailingWhitespace_Trims()
    {
        var alice = await Seed("  Alice\t", 1);
        var carol = await Seed("Carol", 2);

        await Run();

        Assert.Equal("Alice", await NameOf(alice));
        Assert.Equal("Carol", await NameOf(carol));
        await AssertNormalized();
    }

    [Fact]
    public async Task Perform_UnicodeWhitespace_Trims()
    {
        var nbsp = await Seed("\u00A0Alice\u00A0", 1);
        var ideographic = await Seed("\u3000Carol\u3000", 2);

        await Run();

        Assert.Equal("Alice", await NameOf(nbsp));
        Assert.Equal("Carol", await NameOf(ideographic));
    }

    [Fact]
    public async Task Perform_TrimmedNameAlreadyExists_ExistingUserKeepsName()
    {
        var clean = await Seed("Bob", 2);
        var dirtyAdmin = await Seed("Bob ", 1, isAdmin: true);

        await Run();

        Assert.Equal("Bob", await NameOf(clean));
        Assert.Equal("Bob2", await NameOf(dirtyAdmin));
        Assert.True(await IsAdmin(dirtyAdmin));
        Assert.False(await IsAdmin(clean));
        await AssertNormalized();
    }

    [Fact]
    public async Task Perform_TrimmedNameExistsWithDifferentCase_RenamesWithSuffix()
    {
        var clean = await Seed("Bob", 1);
        var dirty = await Seed("bob ", 2);

        await Run();

        Assert.Equal("Bob", await NameOf(clean));
        Assert.Equal("bob2", await NameOf(dirty));
    }

    [Fact]
    public async Task Perform_TwoWhitespaceOnlyUsers_RenamedSequentially()
    {
        // Seeded in descending InternalId order, so the result proves the ordering and not the insertion order.
        var second = await Seed(" ", 2);
        var first = await Seed("  ", 1);

        await Run();

        Assert.Equal("User1", await NameOf(first));
        Assert.Equal("User2", await NameOf(second));
        await AssertNormalized();
    }

    [Fact]
    public async Task Perform_WhitespaceOnlyWhenUser1Exists_SkipsTakenName()
    {
        await Seed("User1", 1);
        var blank = await Seed(" ", 2);

        await Run();

        Assert.Equal("User2", await NameOf(blank));
    }

    [Fact]
    public async Task Perform_WhitespaceOnlyWhenLowercaseUser1Exists_SkipsTakenName()
    {
        await Seed("user1", 1);
        var blank = await Seed(" ", 2);

        await Run();

        Assert.Equal("User2", await NameOf(blank));
    }

    [Fact]
    public async Task Perform_WhitespaceOnlySoleAdmin_RenamedAndStillAdmin()
    {
        var admin = await Seed(" ", 1, isAdmin: true);

        await Run();

        using var ctx = CreateDbContext();
        var user = await ctx.Users.Include(u => u.Permissions).SingleAsync(u => u.Id.Equals(admin), TestContext.Current.CancellationToken);
        Assert.Equal("User1", user.Username);
        Assert.Contains(user.Permissions, p => p.Kind == PermissionKind.IsAdministrator && p.Value);
    }

    [Fact]
    public async Task Perform_CollisionWithAdmin_AdminGetsTrimmedName()
    {
        var other = await Seed(" Bob", 1);
        var admin = await Seed("Bob ", 5, isAdmin: true);

        await Run();

        Assert.Equal("Bob", await NameOf(admin));
        Assert.Equal("Bob2", await NameOf(other));
        Assert.True(await IsAdmin(admin));
        Assert.False(await IsAdmin(other));
    }

    [Fact]
    public async Task Perform_TwoNonAdminsCollide_LowestInternalIdWins()
    {
        var seven = await Seed("Bob ", 7);
        var three = await Seed(" Bob", 3);

        await Run();

        Assert.Equal("Bob", await NameOf(three));
        Assert.Equal("Bob2", await NameOf(seven));
    }

    [Fact]
    public async Task Perform_SuffixSkipsExistingName()
    {
        await Seed("Bob", 1);
        await Seed("Bob2", 2);
        var dirty = await Seed("Bob ", 3);

        await Run();

        Assert.Equal("Bob3", await NameOf(dirty));
    }

    [Fact]
    public async Task Perform_GeneratedNameDoesNotStealRealTrimmedName()
    {
        await Seed("Bob", 1);
        var bob = await Seed("Bob ", 2);
        var bob2 = await Seed(" Bob2 ", 3);

        await Run();

        Assert.Equal("Bob2", await NameOf(bob2));
        Assert.Equal("Bob3", await NameOf(bob));
    }

    [Fact]
    public async Task Perform_TwoAdminsCollide_LowestInternalIdWins()
    {
        var seven = await Seed("Bob ", 7, isAdmin: true);
        var three = await Seed(" Bob", 3, isAdmin: true);
        var one = await Seed("\tbob", 1);

        await Run();

        Assert.Equal("Bob", await NameOf(three));
        Assert.Equal("Bob2", await NameOf(seven));
        Assert.Equal("bob3", await NameOf(one));
    }

    [Fact]
    public async Task Perform_StaleNormalizedNameOnDirtyUser_IsNotReused()
    {
        // "Bob " carries a stale key that equals the key the admin " Alice" would be given. The migration reserves
        // such keys (even for their owner), so the admin must not take it: SQLite checks the unique index per
        // statement, and whether the updates run in a safe order is up to EF Core. Whether the old code would
        // have crashed therefore depends on that order, but it would have handed "Alice" to the admin.
        var bob = await Seed("Bob ", 1, normalizedUsername: "ALICE");
        var alice = await Seed(" Alice", 2, isAdmin: true);

        await Run();

        Assert.Equal("Alice2", await NameOf(alice));
        Assert.Equal("Bob", await NameOf(bob));
        using var ctx = CreateDbContext();
        var keys = await ctx.Users.Select(u => u.NormalizedUsername).ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(keys.Count, keys.Distinct().Count());
        await AssertNormalized();
    }

    [Fact]
    public async Task Perform_SurrogatePairAtTruncationPoint_IsNotSplit()
    {
        var baseName = new string('A', 253) + "\U0001F600";
        var clean = await Seed(baseName, 1);
        var dirty = await Seed(" " + baseName, 2);

        await Run();

        Assert.Equal(baseName, await NameOf(clean));
        var name = await NameOf(dirty);
        Assert.Equal(new string('A', 253) + "2", name);
        Assert.DoesNotContain(name, char.IsSurrogate);
    }

    [Fact]
    public async Task Perform_InternalInvalidWhitespace_OnlyTrims()
    {
        var user = await Seed(" Al\tice ", 1);

        await Run();

        Assert.Equal("Al\tice", await NameOf(user));
    }

    [Fact]
    public async Task Perform_LongName_SuffixRespectsMaxLength()
    {
        var exact = await Seed(new string('A', 255), 1);
        var dirty = await Seed(" " + new string('A', 255), 2);

        await Run();

        Assert.Equal(new string('A', 255), await NameOf(exact));
        var name = await NameOf(dirty);
        Assert.Equal(new string('A', 254) + "2", name);
        await AssertNormalized();
    }

    [Fact]
    public async Task Perform_NonAsciiCollision_KeepsNormalizedUsernameConsistent()
    {
        await Seed("Ñoño", 1);
        var dirty = await Seed("ñoño ", 2);
        var longDirty = await Seed(new string('é', 255) + " ", 3);
        await Seed(new string('É', 255), 4);

        await Run();

        Assert.Equal("ñoño2", await NameOf(dirty));
        Assert.Equal(new string('é', 254) + "2", await NameOf(longDirty));
        await AssertNormalized();
    }

    [Fact]
    public async Task Perform_Rename_CreatesActivityLogPerUser()
    {
        var bob = await Seed("Bob ", 1);
        var blank = await Seed(" ", 2);
        await Seed("Carol", 3);

        await Run();

        using var ctx = CreateDbContext();
        var logs = await ctx.ActivityLogs.ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, logs.Count);
        Assert.All(logs, l =>
        {
            Assert.Equal("UserRenamed", l.Type);
            Assert.Equal(LogLevel.Warning, l.LogSeverity);
        });
        Assert.Equal(new[] { bob, blank }.Order(), logs.Select(l => l.UserId).Order());
        Assert.Equal(
            "User 'Bob ' was renamed to 'Bob' because usernames can no longer start or end with whitespace",
            logs.Single(l => l.UserId.Equals(bob)).Name);
        Assert.Equal(
            "User ' ' was renamed to 'User1' because usernames can no longer start or end with whitespace",
            logs.Single(l => l.UserId.Equals(blank)).Name);
    }

    [Fact]
    public async Task Perform_LongNames_ActivityNameTruncatedTo512()
    {
        var user = await Seed(new string('C', 254) + " ", 1);

        await Run();

        using var ctx = CreateDbContext();
        var log = await ctx.ActivityLogs.SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(user, log.UserId);
        Assert.Equal(512, log.Name.Length);
        Assert.StartsWith("User '" + new string('C', 254) + " ' was renamed to '", log.Name, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Perform_CleanUserWithStaleNormalizedName_KeyStaysReserved()
    {
        // Clean users whose stored NormalizedUsername is stale: both the stored key and the real name stay taken.
        await Seed("Bob", 1, normalizedUsername: "STALE");
        await Seed("Carl", 2, normalizedUsername: "OLDCARL");
        var stale = await Seed("Stale ", 3);
        var carl = await Seed("Carl ", 4);

        await Run();

        Assert.Equal("Stale2", await NameOf(stale));
        Assert.Equal("Carl2", await NameOf(carl));
    }

    [Fact]
    public async Task Perform_EqualInternalIds_LowerIdWins()
    {
        var first = Guid.Parse("7f000000-0000-0000-0000-000000000001");
        var second = Guid.Parse("10000000-0000-0000-0000-000000000002");
        await Seed("Bob ", 5, id: first);
        await Seed(" Bob", 5, id: second);
        var winner = first.CompareTo(second) < 0 ? first : second;
        var loser = winner.Equals(first) ? second : first;

        await Run();

        Assert.Equal("Bob", await NameOf(winner));
        Assert.Equal("Bob2", await NameOf(loser));
    }

    [Fact]
    public async Task Perform_TwoNonAdminLosers_SuffixedInInternalIdOrder()
    {
        await Seed("Bob", 1);
        var nine = await Seed("Bob ", 9);
        var four = await Seed(" Bob", 4);

        await Run();

        Assert.Equal("Bob2", await NameOf(four));
        Assert.Equal("Bob3", await NameOf(nine));
    }

    [Theory]
    [InlineData("Straße", "straße ", "straße2")]
    [InlineData("Müller", "müller ", "müller2")]
    public async Task Perform_NonAsciiCaseCollision_RenamesWithSuffix(string clean, string dirty, string expected)
    {
        var cleanId = await Seed(clean, 1);
        var dirtyId = await Seed(dirty, 2);

        await Run();

        Assert.Equal(clean, await NameOf(cleanId));
        Assert.Equal(expected, await NameOf(dirtyId));
        await AssertNormalized();
    }

    [Fact]
    public async Task Perform_InvalidNameAfterTrim_LogsAdditionalWarning()
    {
        await Seed(" Al\tice ", 1);
        await Seed(" . ", 2);
        await Seed(" Valid ", 3);

        await Run();

        var warnings = _logs.Messages.Where(m => m.Level == LogLevel.Warning).Select(m => m.Message).ToList();
        Assert.Equal(3, warnings.Count(m => m.StartsWith("Renamed user ", StringComparison.Ordinal)));
        var invalid = warnings.Where(m => m.Contains("still contains characters", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, invalid.Count);
        Assert.Contains(invalid, m => m.Contains("Al\tice", StringComparison.Ordinal));
        Assert.DoesNotContain(invalid, m => m.Contains("Valid", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Perform_Rename_LogsWarningPerRenameAndSummary()
    {
        var bob = await Seed("Bob ", 1);
        await Seed(" ", 2);

        await Run();

        var renamed = _logs.Messages.Where(m => m.Level == LogLevel.Warning).ToList();
        Assert.Equal(2, renamed.Count);
        Assert.All(renamed, m => Assert.StartsWith("Renamed user ", m.Message, StringComparison.Ordinal));
        Assert.Contains(renamed, m => m.Message.Contains(bob.ToString(), StringComparison.OrdinalIgnoreCase)
            && m.Message.Contains("from Bob  to Bob", StringComparison.Ordinal));
        Assert.Contains(_logs.Messages, m => m.Level == LogLevel.Information
            && m.Message.Equals("Renamed 2 users with leading or trailing whitespace in their username.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Perform_NoDirtyUsers_LogsInformationOnly()
    {
        await Seed("Alice", 1);

        await Run();

        var message = Assert.Single(_logs.Messages);
        Assert.Equal(LogLevel.Information, message.Level);
        Assert.Equal("No usernames with leading or trailing whitespace found.", message.Message);
    }

    [Fact]
    public void Migration_RunsInCoreStageAfterUniqueNormalizedUsernameIndex()
    {
        var attribute = typeof(TrimUsernameWhitespace)
            .GetCustomAttributes(typeof(JellyfinMigrationAttribute), false)
            .Cast<JellyfinMigrationAttribute>()
            .Single();

        Assert.Equal(JellyfinMigrationStageTypes.CoreInitialisation, attribute.Stage);

        // Same key format as CodeMigration.BuildCodeMigrationId; Core stage orders EF and code migrations by this key.
        var key = attribute.Order.ToString("yyyyMMddHHmmsss", CultureInfo.InvariantCulture) + "_" + attribute.Name;
        Assert.True(
            string.CompareOrdinal(key, "20260524120336_AddUniqueNormalizedUsernameIndex") > 0,
            $"Migration key {key} must sort after the unique NormalizedUsername index migration.");
    }

    [Fact]
    public async Task Perform_SecondRun_IsNoOp()
    {
        await Seed("Bob", 1);
        await Seed("Bob ", 2);
        await Seed(" ", 3);
        await Seed("Carol", 4);

        await Run();
        var afterFirst = await Snapshot();
        var logCount = await ActivityLogCount();

        await Run();

        Assert.Equal(afterFirst, await Snapshot());
        Assert.Equal(logCount, await ActivityLogCount());
    }

    [Fact]
    public async Task Perform_NoDirtyUsers_ChangesNothing()
    {
        await Seed("Alice", 1);
        var before = await Snapshot();

        await Run();

        Assert.Equal(before, await Snapshot());
        Assert.Equal(0, await ActivityLogCount());
    }

    private async Task<Guid> Seed(string name, long internalId, bool isAdmin = false, string? normalizedUsername = null, Guid? id = null)
    {
        var user = new User(name, "auth", "reset") { Id = id ?? Guid.NewGuid(), InternalId = internalId };
        if (normalizedUsername is not null)
        {
            user.NormalizedUsername = normalizedUsername;
        }

        user.SetPermission(PermissionKind.IsAdministrator, isAdmin);

        using var ctx = CreateDbContext();
        ctx.Users.Add(user);
        await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
        return user.Id;
    }

    private async Task<string> NameOf(Guid id)
    {
        using var ctx = CreateDbContext();
        return (await ctx.Users.SingleAsync(u => u.Id.Equals(id), TestContext.Current.CancellationToken)).Username;
    }

    private async Task<bool> IsAdmin(Guid id)
    {
        using var ctx = CreateDbContext();
        var user = await ctx.Users.Include(u => u.Permissions).SingleAsync(u => u.Id.Equals(id), TestContext.Current.CancellationToken);
        return user.Permissions.Any(p => p.Kind == PermissionKind.IsAdministrator && p.Value);
    }

    private async Task AssertNormalized()
    {
        using var ctx = CreateDbContext();
        var users = await ctx.Users.ToListAsync(TestContext.Current.CancellationToken);
        Assert.All(users, u =>
        {
            Assert.Equal(u.Username.ToUpperInvariant(), u.NormalizedUsername);
            Assert.True(u.Username.Length <= 255);
            Assert.Equal(u.Username.Trim(), u.Username);
        });
    }

    private async Task<List<(Guid Id, string Username, uint RowVersion)>> Snapshot()
    {
        using var ctx = CreateDbContext();
        var users = await ctx.Users.OrderBy(u => u.InternalId).ToListAsync(TestContext.Current.CancellationToken);
        return users.Select(u => (u.Id, u.Username, u.RowVersion)).ToList();
    }

    private async Task<int> ActivityLogCount()
    {
        using var ctx = CreateDbContext();
        return await ctx.ActivityLogs.CountAsync(TestContext.Current.CancellationToken);
    }

    private Task Run() => CreateMigration().PerformAsync(TestContext.Current.CancellationToken);

    private JellyfinDbContext CreateDbContext() => new(
        _dbOptions,
        NullLogger<JellyfinDbContext>.Instance,
        new SqliteDatabaseProvider(new Mock<IApplicationPaths>().Object, NullLogger<SqliteDatabaseProvider>.Instance),
        new NoLockBehavior(NullLogger<NoLockBehavior>.Instance));

    private TrimUsernameWhitespace CreateMigration()
    {
        var factory = new Mock<IDbContextFactory<JellyfinDbContext>>();
        factory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(CreateDbContext);

        return new TrimUsernameWhitespace(
            new StartupLogger<TrimUsernameWhitespace>(_logs),
            factory.Object);
    }

    private sealed class CapturingLogger : ILogger<TrimUsernameWhitespace>
    {
        public List<(LogLevel Level, string Message)> Messages { get; } = new();

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Messages.Add((logLevel, formatter(state, exception)));
    }
}
