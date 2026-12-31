using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Persistence;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Orchestration;

/// <summary>
/// What plugins can do between the stages, in real scans.
/// </summary>
[Collection(ServerHostTests.Name)]
public class InterceptorTests
{
    private const string Alien = "Alien (1979)/Alien (1979).mkv";
    private const string Brazil = "Brazil (1985)/Brazil (1985).mkv";
    private const string FirstEpisode = "Firefly/Season 1/Firefly S01E01.mkv";

    private readonly FakeInterceptor _interceptor = new();

    [Fact]
    public async Task FileScan_Null_LeavesTheFileAsItIs()
    {
        await using var host = await CreateAsync(Movies());
        _interceptor.File = f => f.Path.Contains("Brazil", StringComparison.Ordinal) ? null : f;
        await host.ScanAsync();
        Assert.Equal(["Alien (1979)"], GetNames<Movie>(host));

        _interceptor.File = f => f;
        await host.ScanAsync();
        Assert.Equal(["Alien (1979)", "Brazil (1985)"], GetNames<Movie>(host));

        // It is stored by now, and being left out is not the same as being gone.
        _interceptor.File = _ => null;
        await host.ScanAsync(ScanMode.ScanAll);
        Assert.Equal(["Alien (1979)", "Brazil (1985)"], GetNames<Movie>(host));
    }

    [Fact]
    public async Task FileScan_NeedsRefresh_ScansUnchangedFile()
    {
        await using var host = await CreateAsync(Movies());
        await host.ScanAsync();
        var enriched = new ConcurrentQueue<string>();
        _interceptor.Enriched = i =>
        {
            enriched.Enqueue(i.Item.Name);
            return i;
        };
        await host.ScanAsync();
        Assert.Empty(enriched);

        _interceptor.File = f => f with { NeedsRefresh = f.Path.Contains("Brazil", StringComparison.Ordinal) };
        await host.ScanAsync();
        Assert.Contains("Brazil (1985)", enriched);
        Assert.DoesNotContain("Alien (1979)", enriched);
    }

    [Fact]
    public async Task Identification_CanBeCorrectedOrDropped()
    {
        await using var host = await CreateAsync(Movies());
        _interceptor.Identified = r => r.File.Path.Contains("Brazil", StringComparison.Ordinal)
            ? null
            : r with { Candidates = [r.Best with { Info = r.Best.Info with { Name = "Corrected" } }] };

        await host.ScanAsync();

        Assert.Equal(["Corrected"], GetNames<Movie>(host));
    }

    [Fact]
    public async Task Aggregation_SeesItemsAndContainers()
    {
        await using var host = await CreateAsync(new FixtureLibrary("Shows", CollectionType.tvshows, FirstEpisode));
        var seen = new ConcurrentQueue<(Type Type, bool IsContainer)>();
        _interceptor.Built = i =>
        {
            seen.Enqueue((i.Item.GetType(), i.IsContainer));
            i.Item.Overview = "From the plugin";
            return i;
        };

        await host.ScanAsync();

        Assert.Equal([(typeof(Episode), false), (typeof(Season), true), (typeof(Series), true)], seen.OrderBy(s => s.Type.Name));
        Assert.All(host.GetItems().Where(i => i is Series or Season or Episode), i => Assert.Equal("From the plugin", i.Overview));
    }

    [Fact]
    public async Task Enrichment_ChangeIsStored_InScansAndSingleRefreshes()
    {
        await using var host = await CreateAsync(Movies());
        _interceptor.Enriched = i => ChangeOverview(i, "Scan");
        await host.ScanAsync();
        Assert.All(host.GetItems().OfType<Movie>(), m => Assert.Equal("Scan", m.Overview));

        _interceptor.Enriched = i => ChangeOverview(i, "Refresh");
        var options = new MetadataRefreshOptions(new DirectoryService(host.FileSystem));
        await host.GetService<IItemRefresher>().RefreshAsync(host.GetItem<Movie>(Alien), options, TestContext.Current.CancellationToken);
        Assert.Equal(("Refresh", "Scan"), (host.GetItem<Movie>(Alien).Overview, host.GetItem<Movie>(Brazil).Overview));
    }

    [Fact]
    public async Task Persistence_PlanCanBeChanged_AndResultIsSeen()
    {
        await using var host = await CreateAsync(Movies());
        _interceptor.Plan = p => p with { Operations = p.Operations.Where(o => o.Item?.Path != host.GetPath(Brazil)).ToList() };
        var inserted = new ConcurrentQueue<Guid>();
        _interceptor.Result = r =>
        {
            Assert.True(r.Committed);
            r.Inserted.ToList().ForEach(inserted.Enqueue);
        };

        await host.ScanAsync();

        Assert.Equal(["Alien (1979)"], GetNames<Movie>(host));
        Assert.Contains(host.GetItem<Movie>(Alien).Id, inserted);
    }

    [Fact]
    public async Task FailingInterceptors_AreLoggedAndIgnored()
    {
        _interceptor.File = _ => throw new InvalidOperationException();

        // What a timeout in a plugin looks like. The scan itself was not cancelled.
        _interceptor.Identified = _ => throw new TaskCanceledException();
        _interceptor.Built = _ => throw new InvalidOperationException();
        _interceptor.Enriched = _ => throw new InvalidOperationException();
        _interceptor.Plan = _ => throw new InvalidOperationException();
        _interceptor.Result = _ => throw new InvalidOperationException();
        await using var host = await CreateAsync(Movies());

        var result = await host.Scanner.RunAsync(new ScanRequest(), null, TestContext.Current.CancellationToken);

        Assert.Equal((ScanStatus.Completed, null), (result.Status, result.Error));
        Assert.Equal(["Alien (1979)", "Brazil (1985)"], GetNames<Movie>(host));
        Assert.All(
            (string[])[nameof(IFileScanInterceptor), nameof(IIdentificationInterceptor), nameof(IAggregationInterceptor), nameof(IEnrichmentInterceptor), nameof(IPersistenceInterceptor)],
            name => Assert.Contains(host.Errors, e => e.Contains(name, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Interceptors_RunInOrder()
    {
        var second = new FakeInterceptor { Order = 2, Enriched = i => ChangeOverview(i, i.Item.Overview + " second") };
        _interceptor.Order = 1;
        _interceptor.Enriched = i => ChangeOverview(i, "first");
        await using var host = await PersistenceHost.CreateAsync(Movies(), services => services
            .AddSingleton<IEnrichmentInterceptor>(second)
            .AddSingleton<IEnrichmentInterceptor>(_interceptor));

        await host.ScanAsync();

        Assert.Equal("first second", host.GetItem<Movie>(Alien).Overview);
    }

    [Fact]
    public async Task PluginEnricher_ReplacesTheBuiltInOne()
    {
        var enricher = new Mock<IMetadataEnricher>();
        enricher.Setup(e => e.CanEnrich(It.IsAny<IdentifiedItem>())).Returns((IdentifiedItem i) => i.Item is Movie);
        enricher.Setup(e => e.EnrichAsync(It.IsAny<IdentifiedItem>(), It.IsAny<ScanContext>(), It.IsAny<EnrichmentOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IdentifiedItem i, ScanContext _, EnrichmentOptions _, CancellationToken _) => ChangeOverview(new EnrichedItem { Source = i, Item = i.Item }, "Plugin"));
        var registered = new ServiceCollection().AddScanner().Count(d => d.ServiceType == typeof(IMetadataEnricher));
        await using var host = await PersistenceHost.CreateAsync(Movies(), services =>
        {
            // The server's own come first, as when a plugin is loaded.
            services.AddScanner();
            services.AddSingleton(enricher.Object);
        });

        Assert.Equal(registered + 1, host.GetService<IEnumerable<IMetadataEnricher>>().Count());
        await host.ScanAsync();

        Assert.All(host.GetItems().OfType<Movie>(), m => Assert.Equal("Plugin", m.Overview));
    }

    private static FixtureLibrary Movies() => new("Movies", CollectionType.movies, Alien + "\n" + Brazil);

    private static EnrichedItem ChangeOverview(EnrichedItem item, string overview)
    {
        item.Item.Overview = overview;
        return item with { MetadataChanged = true };
    }

    private static IEnumerable<string> GetNames<T>(PersistenceHost host)
        where T : BaseItem
        => host.GetItems().OfType<T>().Select(i => i.Name).Order(StringComparer.Ordinal);

    private Task<PersistenceHost> CreateAsync(FixtureLibrary library)
        => PersistenceHost.CreateAsync(library, services => services
            .AddSingleton<IFileScanInterceptor>(_interceptor)
            .AddSingleton<IIdentificationInterceptor>(_interceptor)
            .AddSingleton<IAggregationInterceptor>(_interceptor)
            .AddSingleton<IEnrichmentInterceptor>(_interceptor)
            .AddSingleton<IPersistenceInterceptor>(_interceptor));

    private sealed class FakeInterceptor : IFileScanInterceptor, IIdentificationInterceptor, IAggregationInterceptor, IEnrichmentInterceptor, IPersistenceInterceptor
    {
        public string Name => "Fake";

        public int Order { get; set; }

        public Func<ScannedFile, ScannedFile?> File { get; set; } = f => f;

        public Func<IdentificationResult, IdentificationResult?> Identified { get; set; } = r => r;

        public Func<IdentifiedItem, IdentifiedItem> Built { get; set; } = i => i;

        public Func<EnrichedItem, EnrichedItem> Enriched { get; set; } = i => i;

        public Func<PersistencePlan, PersistencePlan> Plan { get; set; } = p => p;

        public Action<PersistenceResult> Result { get; set; } = _ => { };

        public ValueTask<ScannedFile?> InterceptAsync(ScannedFile file, ScanContext context, CancellationToken cancellationToken) => ValueTask.FromResult(File(file));

        public ValueTask<IdentificationResult?> InterceptAsync(IdentificationResult result, ScanContext context, CancellationToken cancellationToken) => ValueTask.FromResult(Identified(result));

        public ValueTask<IdentifiedItem> InterceptAsync(IdentifiedItem item, ScanContext context, CancellationToken cancellationToken) => ValueTask.FromResult(Built(item));

        public ValueTask<EnrichedItem> InterceptAsync(EnrichedItem item, ScanContext context, EnrichmentOptions options, CancellationToken cancellationToken) => ValueTask.FromResult(Enriched(item));

        public ValueTask<PersistencePlan> BeforeWriteAsync(PersistencePlan plan, CancellationToken cancellationToken) => ValueTask.FromResult(Plan(plan));

        public ValueTask AfterCommitAsync(PersistenceResult result, CancellationToken cancellationToken)
        {
            Result(result);
            return ValueTask.CompletedTask;
        }
    }
}
