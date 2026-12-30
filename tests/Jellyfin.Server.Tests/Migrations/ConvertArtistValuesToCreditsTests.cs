using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Locking;
using Jellyfin.Database.Providers.Sqlite;
using Jellyfin.Server.Migrations.Routines;
using Jellyfin.Server.ServerSetupApp;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Tests.Migrations;

/// <summary>
/// Runs the conversion against a real SQLite database so the queries are actually translated.
/// </summary>
public sealed class ConvertArtistValuesToCreditsTests : IDisposable
{
    private const string ArtistType = "MediaBrowser.Controller.Entities.Audio.MusicArtist";
    private static readonly Guid _trackId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid _albumId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid _artistId = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");

    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<JellyfinDbContext> _dbOptions;

    public ConvertArtistValuesToCreditsTests()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        _dbOptions = new DbContextOptionsBuilder<JellyfinDbContext>().UseSqlite(_connection).Options;

        using var ctx = CreateDbContext();
        ctx.Database.EnsureCreated();
        ctx.Database.ExecuteSqlRaw("CREATE TABLE ItemValues (ItemValueId TEXT PRIMARY KEY, Type INTEGER NOT NULL, Value TEXT NOT NULL, CleanValue TEXT NOT NULL)");
        ctx.Database.ExecuteSqlRaw("CREATE TABLE ItemValuesMap (ItemValueId TEXT NOT NULL, ItemId TEXT NOT NULL, PRIMARY KEY (ItemValueId, ItemId))");
        ctx.BaseItems.Add(new BaseItemEntity { Id = _trackId, Type = "MediaBrowser.Controller.Entities.Audio.Audio", Name = "Track" });
        ctx.BaseItems.Add(new BaseItemEntity { Id = _albumId, Type = "MediaBrowser.Controller.Entities.Audio.MusicAlbum", Name = "Album" });
        ctx.BaseItems.Add(new BaseItemEntity { Id = _artistId, Type = ArtistType, Name = "Björk", CleanName = "bjork", DateCreated = DateTime.UtcNow });
        ctx.SaveChanges();
    }

    public void Dispose() => _connection.Dispose();

    [Fact]
    public async Task PerformAsync_ArtistValues_BecomeOneLinkedCreditPerKind()
    {
        using (var ctx = CreateDbContext())
        {
            LegacyItemValues.Write(
                ctx,
                [
                    (Guid.NewGuid(), LegacyItemValues.Artist, "Björk", "bjork", [_trackId]),
                    (Guid.NewGuid(), LegacyItemValues.AlbumArtist, "Björk", "bjork", [_trackId, _albumId]),
                    (Guid.NewGuid(), LegacyItemValues.Genre, "Pop", "pop", [_trackId])
                ]);

            // Already credited, but not linked to the artist yet.
            var credit = new People { Id = Guid.NewGuid(), Name = "Bjork", CleanName = "bjork", PersonType = "Artist" };
            ctx.Peoples.Add(credit);
            ctx.PeopleBaseItemMap.Add(new PeopleBaseItemMap { Item = null!, ItemId = _trackId, People = null!, PeopleId = credit.Id, Role = string.Empty });
            await ctx.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var factory = new Mock<IDbContextFactory<JellyfinDbContext>>();
        factory.Setup(f => f.CreateDbContextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(CreateDbContext);
        await new ConvertArtistValuesToCredits(Mock.Of<IStartupLogger<ConvertArtistValuesToCredits>>(), factory.Object)
            .PerformAsync(TestContext.Current.CancellationToken);

        using var result = CreateDbContext();
        Assert.Equal(["AlbumArtist", "Artist"], result.Peoples.Select(p => p.PersonType!).OrderBy(t => t).ToArray());
        Assert.All(result.Peoples, p => Assert.Equal(_artistId, p.ItemId));
        Assert.Equal(_trackId, Assert.Single(result.PeopleBaseItemMap.Where(m => m.People.PersonType == "Artist")).ItemId);
        Assert.Equal(
            [_trackId, _albumId],
            result.PeopleBaseItemMap.Where(m => m.People.PersonType == "AlbumArtist").Select(m => m.ItemId).AsEnumerable().OrderBy(id => id.ToString(), StringComparer.Ordinal));
        var remaining = await LegacyItemValues.ReadValuesAsync(
            result,
            [LegacyItemValues.Artist, LegacyItemValues.AlbumArtist, LegacyItemValues.Genre],
            TestContext.Current.CancellationToken);
        Assert.Equal(LegacyItemValues.Genre, Assert.Single(remaining).Type);
        Assert.Single(await LegacyItemValues.ReadLinksAsync(result, remaining, TestContext.Current.CancellationToken));
    }

    private JellyfinDbContext CreateDbContext() => new(
        _dbOptions,
        NullLogger<JellyfinDbContext>.Instance,
        new SqliteDatabaseProvider(null!, NullLogger<SqliteDatabaseProvider>.Instance),
        new NoLockBehavior(NullLogger<NoLockBehavior>.Instance));
}
