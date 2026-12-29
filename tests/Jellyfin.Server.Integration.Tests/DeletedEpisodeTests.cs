using System;
using System.IO;
using System.Net.Http.Json;
using System.Threading.Tasks;
using Emby.Server.Implementations.Library;
using Jellyfin.Database.Implementations;
using Jellyfin.Extensions.Json;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Server.Integration.Tests;

public sealed class DeletedEpisodeTests
{
    [Fact]
    public async Task NextUp_PreviousEpisodeRemoved_StillOffersNextEpisode()
    {
        using var factory = new JellyfinApplicationFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.AddAuthHeader(await AuthHelper.CompleteStartupAsync(client));
        var ct = TestContext.Current.CancellationToken;
        var library = (LibraryManager)factory.Services.GetRequiredService<ILibraryManager>();
        var db = factory.Services.GetRequiredService<IDbContextFactory<JellyfinDbContext>>();
        var paths = factory.Services.GetRequiredService<IServerApplicationPaths>();
        var root = Path.Combine(paths.DataPath, "sample-library");
        var folder = Directory.CreateDirectory(Path.Combine(root, "Sample (2020)", "Season 01"));
        var four = Path.Combine(folder.FullName, "Sample S01E04.mkv");
        var five = Path.Combine(folder.FullName, "Sample S01E05.mkv");
        await File.WriteAllBytesAsync(four, new byte[1024], ct);
        await File.WriteAllBytesAsync(five, new byte[1024], ct);
        var options = new LibraryOptions
        {
            PathInfos = [new MediaPathInfo(root)],
            TypeOptions = [new() { Type = "Series" }, new() { Type = "Season" }, new() { Type = "Episode" }],
            EnableRealtimeMonitor = false
        };
        await library.AddVirtualFolder("Shows", CollectionTypeOptions.tvshows, options, false);
        await library.ValidateMediaLibraryInternal(new Progress<double>(), ct);

        await using var context = await db.CreateDbContextAsync(ct);
        var previous = await context.BaseItems.AsNoTracking().SingleAsync(i => i.IndexNumber == 4, ct);
        var next = await context.BaseItems.AsNoTracking().SingleAsync(i => i.IndexNumber == 5, ct);
        using var mark = await client.PostAsync($"/UserPlayedItems/{previous.Id}", null, ct);
        mark.EnsureSuccessStatusCode();

        async Task<Guid> NextUpAsync()
        {
            var data = await client.GetFromJsonAsync<QueryResult<BaseItemDto>>("/Shows/NextUp", JsonDefaults.Options, ct);
            return Assert.Single(data!.Items).Id;
        }

        Assert.Equal(next.Id, await NextUpAsync());
        File.Delete(four);
        await library.ValidateMediaLibraryInternal(new Progress<double>(), ct);

        Assert.False(await context.BaseItems.AnyAsync(i => i.Id.Equals(previous.Id), ct));
        Assert.Equal(next.Id, await NextUpAsync());

        using var reset = await client.DeleteAsync($"/UserPlayedItems/{previous.SeriesId}", ct);
        reset.EnsureSuccessStatusCode();
        var afterReset = await client.GetFromJsonAsync<QueryResult<BaseItemDto>>("/Shows/NextUp", JsonDefaults.Options, ct);
        Assert.Empty(afterReset!.Items);
    }
}
