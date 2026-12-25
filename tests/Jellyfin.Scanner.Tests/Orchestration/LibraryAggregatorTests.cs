using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Emby.Server.Implementations.Data;
using Emby.Server.Implementations.Library;
using Jellyfin.Database.Implementations;
using Jellyfin.Scanner.Aggregation;
using Jellyfin.Scanner.Interception;
using Jellyfin.Scanner.Persistence;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Providers.Plugins.Tmdb.TV;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Orchestration;

/// <summary>
/// What other parts of the server do at the end of a scan.
/// </summary>
public class LibraryAggregatorTests
{
    /// <summary>
    /// The server only finds public classes outside of the scanner.
    /// </summary>
    [Fact]
    public void AggregatorsOfTheServer_AreFound()
        => Assert.Equal(
            [nameof(DatabaseStatisticsAggregator), nameof(LibraryPosterAggregator), nameof(TmdbMissingEpisodeAggregator)],
            new[] { typeof(DatabaseStatisticsAggregator), typeof(TmdbMissingEpisodeAggregator) }
                .SelectMany(t => t.Assembly.GetExportedTypes())
                .Where(t => t is { IsClass: true, IsAbstract: false } && t.IsAssignableTo(typeof(IScanAggregator)))
                .Select(t => t.Name)
                .Order());

    [Theory]
    [InlineData(ScanMode.ScanAll, 1)]
    [InlineData(ScanMode.ScanChanged, 1)]
    [InlineData(ScanMode.ScanPaths, 0)]
    public async Task LibraryWithoutPoster_IsRefreshed(ScanMode mode, int refreshes)
    {
        var withPoster = new CollectionFolder { Id = Guid.NewGuid(), Name = "Movies" };
        withPoster.SetImage(new ItemImageInfo { Path = "/poster.jpg", Type = ImageType.Primary }, 0);
        var withoutPoster = new CollectionFolder { Id = Guid.NewGuid(), Name = "Shows" };
        var libraryManager = new Mock<ILibraryManager>();
        libraryManager.Setup(m => m.GetUserRootFolder()).Returns(new Folder { Children = [withPoster, withoutPoster] });
        var providerManager = new Mock<IProviderManager>();
        var aggregator = new LibraryPosterAggregator(libraryManager.Object, providerManager.Object, Mock.Of<IFileSystem>(), NullLogger<LibraryPosterAggregator>.Instance);

        Assert.Null(await aggregator.CompleteScanAsync(CreateResult(mode), TestContext.Current.CancellationToken));

        providerManager.Verify(m => m.RefreshSingleItem(withoutPoster, It.IsAny<MetadataRefreshOptions>(), It.IsAny<CancellationToken>()), Times.Exactly(refreshes));
        providerManager.Verify(m => m.RefreshSingleItem(withPoster, It.IsAny<MetadataRefreshOptions>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task FailingAggregator_DoesNotStopTheOthers()
    {
        var broken = new Mock<IScanAggregator>();
        broken.Setup(a => a.Name).Returns("Broken");
        broken.Setup(a => a.CompleteScanAsync(It.IsAny<ScanResult>(), It.IsAny<CancellationToken>())).Throws(new InvalidOperationException("Broken"));
        var database = new Mock<IJellyfinDatabaseProvider>();
        var runner = new PersistenceRunner(
            Mock.Of<IPersistencePlanner>(),
            new PlanWriter(Mock.Of<IPersistenceExecutor>(), new InterceptorChain<IPersistenceInterceptor>([], NullLogger<InterceptorChain<IPersistenceInterceptor>>.Instance), NullLogger<PlanWriter>.Instance),
            [new DatabaseStatisticsAggregator(database.Object), broken.Object],
            NullLogger<PersistenceRunner>.Instance);

        Assert.Empty(await runner.CompleteAsync(CreateResult(ScanMode.ScanAll), new FileScanScopeFactory([]).Create(Guid.NewGuid()), TestContext.Current.CancellationToken));

        broken.Verify(a => a.CompleteScanAsync(It.IsAny<ScanResult>(), It.IsAny<CancellationToken>()), Times.Once);
        database.Verify(d => d.RefreshStatistics(It.IsAny<CancellationToken>()), Times.Once);
    }

    private static ScanResult CreateResult(ScanMode mode) => new() { Request = new ScanRequest { Mode = mode } };
}
