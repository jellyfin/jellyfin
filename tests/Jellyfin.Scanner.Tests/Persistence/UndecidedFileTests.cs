using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Enrichment;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Persistence;

/// <summary>
/// A file that can be a movie as well as an episode, and that nobody online knows. It is stored as what it most likely is, but
/// that is only a guess: it stays incomplete, and the next scan tries to find out again.
/// </summary>
[Collection(ServerHostTests.Name)]
public class UndecidedFileTests
{
    // The folder is not named after the series, so it does not tell either.
    private const string File = "Downloads/Firefly 1x01.mkv";

    private readonly FakeRemoteProvider<Movie, MovieInfo> _movies = new("Movies", _ => null);
    private readonly FakeRemoteProvider<Series, SeriesInfo> _series = new("Series", _ => null);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Undecided_IsDecidedOnceSomebodyKnowsIt(bool isDown)
    {
        await using var host = await CreateAsync(File);
        if (isDown)
        {
            _series.Search = _ => throw new HttpRequestException("The service is down.");
        }

        await ScanAsync(host);
        var guess = host.GetItem<Movie>(File);
        Assert.Equal(default, guess.DateLastRefreshed);
        await host.SetPlayedAsync(guess);

        _series.Search = _ => [new() { Name = "Firefly" }];
        await ScanAsync(host);

        var episode = host.GetItem<Episode>(File);
        var series = Assert.Single(host.GetItems().OfType<Series>());
        var season = Assert.Single(host.GetItems().OfType<Season>());
        Assert.Equal(("Firefly", 1, 1), (series.Name, season.IndexNumber, episode.IndexNumber));
        Assert.Equal((series.Id, season.Id), (episode.SeriesId, episode.SeasonId));
        Assert.Equal(guess.DateCreated, episode.DateCreated);
        Assert.NotEqual(default, episode.DateLastRefreshed);
        Assert.True(host.IsPlayed(episode));

        // From now on it is known.
        _series.Searches.Clear();
        await ScanAsync(host);
        Assert.Equal(episode.Id, host.GetItem<Episode>(File).Id);
        Assert.Empty(_series.Searches);
    }

    [Theory]
    [InlineData(File)]
    [InlineData("Firefly 1x01.mkv")]
    public async Task Undecided_IsNotWrittenInEveryScan(string file)
    {
        await using var host = await CreateAsync(file);
        await ScanAsync(host);
        var stored = GetItems();
        _series.Searches.Clear();

        await ScanAsync(host);

        Assert.Single(_series.Searches);
        Assert.Empty(host.Events);
        Assert.Equal(stored, GetItems());

        // The folders around it are only marked as checked.
        List<(Guid Id, string Type, DateTime? Saved)> GetItems()
            => host.GetItems().Select(i => (i.Id, i.GetType().Name, i is Folder ? (DateTime?)null : i.DateLastSaved)).Order().ToList();
    }

    /// <summary>
    /// The series of a wrong guess must not stay without episodes.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task GuessedEpisode_TurnsOutToBeAMovie()
    {
        const string Name = "Firefly 1x01.mkv";
        await using var host = await CreateAsync(Name);
        await ScanAsync(host);
        Assert.Equal(default, host.GetItem<Episode>(Name).DateLastRefreshed);

        _movies.Search = _ => [new() { Name = "Firefly 1x01" }];
        await ScanAsync(host);

        Assert.NotEqual(default, host.GetItem<Movie>(Name).DateLastRefreshed);
        Assert.DoesNotContain(host.GetItems(), i => i is Series or Season or Episode);
    }

    [Fact]
    public async Task NextEpisode_DecidesTheFirst()
    {
        const string Next = "Downloads/Firefly 1x02.mkv";
        await using var host = await CreateAsync(File);
        await ScanAsync(host);

        host.AddFile(Next);
        await ScanAsync(host);

        Assert.Equal(host.GetItem<Episode>(Next).SeasonId, host.GetItem<Episode>(File).SeasonId);
        Assert.DoesNotContain(host.GetItems(), i => i is Movie);
    }

    /// <summary>
    /// The providers knew the series, but not its metadata, so the episode is incomplete too. That is no reason to guess again.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task DecidedFileWithoutMetadata_StaysWhatItIs()
    {
        var episodes = new FakeRemoteProvider<Episode, EpisodeInfo>("Episodes", _ => throw new HttpRequestException("The service is down."));
        await using var host = await CreateAsync(File, s => s.AddSingleton<IMetadataProvider>(episodes));
        _series.Search = _ => [new() { Name = "Firefly" }];
        await ScanAsync(host);
        var episode = host.GetItem<Episode>(File);
        Assert.Equal(default, episode.DateLastRefreshed);

        _series.Search = _ => throw new HttpRequestException("The service is down.");
        await ScanAsync(host);

        Assert.Equal(episode.Id, host.GetItem<Episode>(File).Id);
    }

    /// <summary>
    /// Whoever refreshes the item, or locks it after editing it, agrees with what it is.
    /// </summary>
    /// <param name="isLocked">Whether the item is locked instead of refreshed.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ItemOfTheUser_KeepsItsType(bool isLocked)
    {
        await using var host = await CreateAsync(File);
        await ScanAsync(host);
        var movie = host.GetItem<Movie>(File);
        if (isLocked)
        {
            movie.IsLocked = true;
            host.Save(movie);
        }
        else
        {
            await ScanAsync(host, new ScanRequest { Mode = ScanMode.EnrichMetadata, ItemIds = [movie.Id] });
        }

        _series.Search = _ => [new() { Name = "Firefly" }];
        await ScanAsync(host);

        Assert.Equal(movie.Id, host.GetItem<Movie>(File).Id);
    }

    /// <summary>
    /// The NFO file of a guess would settle it in the next scan.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Undecided_HasNoMetadataFile()
    {
        var saved = new List<string>();
        var saver = new Mock<IMetadataSaver>();
        saver.Setup(s => s.Name).Returns("Video file");
        saver.Setup(s => s.IsEnabledFor(It.IsAny<BaseItem>(), It.IsAny<ItemUpdateType>())).Returns((BaseItem i, ItemUpdateType _) => i is Video);
        saver.Setup(s => s.SaveAsync(It.IsAny<BaseItem>(), It.IsAny<CancellationToken>()))
            .Callback((BaseItem i, CancellationToken _) => saved.Add(i.GetType().Name))
            .Returns(Task.CompletedTask);
        await using var host = await CreateAsync(File, s => s.AddSingleton(saver.Object));
        await ScanAsync(host);
        Assert.Empty(saved);

        _series.Search = _ => [new() { Name = "Firefly" }];
        await ScanAsync(host);

        Assert.Equal(["Episode"], saved);
    }

    // Unlike the scan of the host, this one can log errors: a provider can be down.
    private static async Task ScanAsync(PersistenceHost host, ScanRequest? request = null)
    {
        host.Events.Clear();
        var result = await host.Scanner.RunAsync(request ?? new ScanRequest(), null, TestContext.Current.CancellationToken);
        Assert.Equal((ScanStatus.Completed, null), (result.Status, result.Error));
    }

    private Task<PersistenceHost> CreateAsync(string file, Action<IServiceCollection>? configure = null)
        => PersistenceHost.CreateAsync(new FixtureLibrary("Mixed", null, file), s =>
        {
            s.AddSingleton<IMetadataProvider>(_movies);
            s.AddSingleton<IMetadataProvider>(_series);
            configure?.Invoke(s);
        });
}
