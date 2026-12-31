using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Enrichment;
using Jellyfin.Scanner.Tests.Persistence;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Orchestration;

/// <summary>
/// The timeout of a web request looks like a cancellation, but nobody has cancelled the scan. It is an error like any other: what it is
/// about gets no metadata for now, and everything else is stored.
/// </summary>
[Collection(ServerHostTests.Name)]
public class TimeoutTests
{
    private const string Alien = "Alien (1979)/Alien (1979).mkv";
    private const string Brazil = "Brazil (1985)/Brazil (1985).mkv";
    private const string Hang = "Hang (1990)/Hang (1990).mkv";

    private bool _isDown = true;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MetadataProvider_LeavesTheOthersAndIsAskedAgain(bool isTimeout)
    {
        var down = new FakeRemoteProvider<Movie, MovieInfo>("Down", i => _isDown && i.Name.StartsWith("Hang", StringComparison.Ordinal)
            ? throw (isTimeout ? CreateTimeout() : new HttpRequestException("Down"))
            : new MetadataResult<Movie> { HasMetadata = true, Item = new Movie { Overview = "Found" } });
        var other = new FakeRemoteProvider<Movie, MovieInfo>("Other", _ => new MetadataResult<Movie> { HasMetadata = true, Item = new Movie { Tagline = "Found" } });
        await using var host = await CreateAsync(CollectionType.movies, s => s.AddSingleton<IMetadataProvider>(down).AddSingleton<IMetadataProvider>(other), Alien, Brazil, Hang);

        await ScanAsync(host);

        Assert.Equal(
            ["Found Found", "Found Found", " Found"],
            host.GetItems().OfType<Movie>().OrderBy(m => m.Path, StringComparer.Ordinal).Select(m => $"{m.Overview} {m.Tagline}"));
        _isDown = false;
        await ScanAsync(host);
        Assert.Equal("Found", host.GetItem<Movie>(Hang).Overview);
    }

    [Fact]
    public async Task CustomProvider_LeavesTheOthers()
    {
        var provider = new Mock<ICustomMetadataProvider<Movie>>();
        provider.Setup(p => p.Name).Returns("Down");
        provider.Setup(p => p.FetchAsync(It.Is<Movie>(m => m.Name.StartsWith("Hang")), It.IsAny<MetadataRefreshOptions>(), It.IsAny<CancellationToken>())).ThrowsAsync(CreateTimeout());
        await using var host = await CreateAsync(CollectionType.movies, s => s.AddSingleton<IMetadataProvider>(provider.Object), Alien, Hang);

        await ScanAsync(host);

        Assert.Equal(2, host.GetItems().OfType<Movie>().Count());
    }

    [Fact]
    public async Task ImageProvider_LeavesTheOthers()
    {
        var provider = new Mock<IRemoteImageProvider>();
        provider.Setup(p => p.Name).Returns("Down");
        provider.Setup(p => p.Supports(It.IsAny<BaseItem>())).Returns((BaseItem i) => i is Movie);
        provider.Setup(p => p.GetSupportedImages(It.IsAny<BaseItem>())).Returns([ImageType.Primary]);
        provider.Setup(p => p.GetImages(It.IsAny<BaseItem>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new RemoteImageInfo { ProviderName = "Down", Type = ImageType.Primary, Url = "https://down.example/poster.jpg", Width = 2000, Height = 3000 }]);
        provider.Setup(p => p.GetImageResponse(It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(CreateTimeout());
        await using var host = await CreateAsync(CollectionType.movies, s => s.AddSingleton<IImageProvider>(provider.Object), Alien, Hang);

        await ScanAsync(host);

        provider.Verify(p => p.GetImageResponse(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.AtLeast(2));
        Assert.Equal(2, host.GetItems().OfType<Movie>().Count());
    }

    // It can be a movie or an episode, so it is searched for before it is an item.
    [Fact]
    public async Task OnlineSearch_LeavesTheOthers()
    {
        var provider = new FakeRemoteProvider<Movie, MovieInfo>("Down", _ => null) { Search = _ => throw CreateTimeout() };
        await using var host = await CreateAsync(null, s => s.AddSingleton<IMetadataProvider>(provider), Alien, "Hang 1x01.mkv");

        await ScanAsync(host);

        Assert.NotEmpty(provider.Searches);
        Assert.Equal(2, host.GetItems().OfType<Video>().Count());
    }

    [Fact]
    public async Task Classifier_LeavesTheOthers()
    {
        var classifier = new Mock<IFileClassificationProvider>();
        classifier.Setup(c => c.Name).Returns("Down");
        classifier.Setup(c => c.CanClassify(It.IsAny<ScannedFile>(), It.IsAny<ScanContext>())).Returns(true);
        classifier.Setup(c => c.ClassifyAsync(It.IsAny<ScannedFile>(), It.IsAny<ScanContext>(), It.IsAny<CancellationToken>())).ThrowsAsync(CreateTimeout());
        await using var host = await CreateAsync(CollectionType.movies, s => s.AddSingleton(classifier.Object), Alien, Hang);

        await ScanAsync(host);

        Assert.Equal(2, host.GetItems().OfType<Movie>().Count());
    }

    [Fact]
    public async Task FileProvider_DeletesNothing()
    {
        var isDown = false;
        var provider = new Mock<IFileScanProvider>();
        provider.Setup(p => p.Name).Returns("Down");
        provider.Setup(p => p.ScanAsync(It.IsAny<LibraryScanRoot>(), It.IsAny<ScanContext>(), It.IsAny<CancellationToken>())).Returns(FindAsync);
        await using var host = await CreateAsync(CollectionType.movies, s => s.AddSingleton(provider.Object), Alien, Hang);
        await ScanAsync(host);

        isDown = true;
        await ScanAsync(host);

        Assert.Equal(2, host.GetItems().OfType<Movie>().Count());

        async IAsyncEnumerable<ScannedFile> FindAsync()
        {
            await Task.Yield();
            if (isDown)
            {
                throw CreateTimeout();
            }

            yield break;
        }
    }

    // Such as the one that adds missing episodes from an online provider.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Aggregator_DoesNotFailTheScan(bool isAtTheEnd)
    {
        var aggregator = new Mock<IScanAggregator>();
        aggregator.Setup(a => a.Name).Returns("Down");
        aggregator.Setup(a => a.Order).Returns(int.MaxValue);
        aggregator.Setup(a => a.AggregateSubtreeAsync(It.IsAny<PersistencePlan>(), It.IsAny<ScanRequest>(), It.IsAny<CancellationToken>()))
            .Returns(() => isAtTheEnd ? ValueTask.FromResult<IReadOnlyList<PersistenceOperation>>([]) : throw CreateTimeout());
        aggregator.Setup(a => a.CompleteScanAsync(It.IsAny<ScanResult>(), It.IsAny<CancellationToken>()))
            .Returns(() => isAtTheEnd ? throw CreateTimeout() : ValueTask.FromResult<PersistencePlan?>(null));
        await using var host = await CreateAsync(CollectionType.movies, s => s.AddSingleton(aggregator.Object), Alien, Hang);

        await ScanAsync(host);

        Assert.Equal(isAtTheEnd ? 2 : 0, host.GetItems().OfType<Movie>().Count());
    }

    private static TaskCanceledException CreateTimeout()
        => new("The request was canceled due to the configured HttpClient.Timeout of 100 seconds elapsing.", new TimeoutException());

    // What failed is in the log, so the check for errors of the host does not fit here.
    private static async Task ScanAsync(PersistenceHost host)
    {
        var result = await host.Scanner.RunAsync(new ScanRequest(), null, TestContext.Current.CancellationToken);
        Assert.Equal((ScanStatus.Completed, null), (result.Status, result.Error));
    }

    private static Task<PersistenceHost> CreateAsync(CollectionType? type, Action<IServiceCollection> configure, params string[] files)
        => PersistenceHost.CreateAsync(new FixtureLibrary("Library", type, string.Join('\n', files)), configure);
}
