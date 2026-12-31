using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Scanner.Tests.Persistence;

/// <summary>
/// Stub files, which stand for a disc that is not in the library.
/// </summary>
[Collection(ServerHostTests.Name)]
public class StubTests
{
    private const string Stub = "Unlabelled Shelf Copy (2020).disc";

    [Fact]
    public async Task StubWithoutType_IsPlaceholder()
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, Stub));

        var results = await host.ScanAsync();

        var movie = host.GetItem<Movie>(Stub);
        Assert.Equal((true, VideoType.VideoFile), (movie.IsPlaceHolder, movie.VideoType));
        Assert.Empty(results[0].Plan.FollowUpJobs);
    }

    [Fact]
    public async Task StubStoredAsRealVideo_IsCorrectedByFullScan()
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, Stub));
        await host.ScanAsync();

        // As an earlier build stored it.
        var movie = host.GetItem<Movie>(Stub);
        movie.IsPlaceHolder = false;
        host.Save(movie);

        await host.ScanAsync(ScanMode.ScanAll);

        Assert.True(host.GetItem<Movie>(Stub).IsPlaceHolder);
    }
}
