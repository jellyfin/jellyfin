using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Providers;
using Xunit;

namespace Jellyfin.Scanner.Tests.Enrichment;

/// <summary>
/// Files of a library without a type, which can be movies as well as episodes.
/// </summary>
[Collection(LegacyScannerTests.Name)]
public sealed class AmbiguityTests : IDisposable
{
    private readonly FakeRemoteProvider<Movie, MovieInfo> _movies = new("Movies", _ => null);
    private readonly FakeRemoteProvider<Series, SeriesInfo> _series = new("Series", _ => null);
    private readonly EnrichmentHost _host;

    public AmbiguityTests()
    {
        _host = new EnrichmentHost([_movies, _series]);
    }

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task Resolve_OtherEpisodesInFolder_AreEpisodes()
    {
        Assert.Equal(["Episode", "Episode"], await ResolveAsync("Show/Show - S01E01.mkv", "Show/Show - S01E02.mkv"));
        Assert.Empty(_series.Searches);
    }

    [Fact]
    public async Task Resolve_MovieFolderLooksLikeSeries_OnlineProviderKnowsMovie()
    {
        _movies.SearchResults = [new() { Name = "Show - S01E01" }];

        Assert.Equal(["Movie"], await ResolveAsync("Show/Show - S01E01.mkv"));
    }

    [Fact]
    public async Task Resolve_SingleEpisode_OnlineProviderKnowsSeries()
    {
        _series.SearchResults = [new() { Name = "SHOW" }];

        Assert.Equal(["Episode"], await ResolveAsync("Show/Show - S01E01.mkv"));
    }

    [Theory]
    [InlineData("Another Show", null)]
    [InlineData("Show", 1950)]
    public async Task Resolve_OnlineProviderKnowsOthersOnly_Undecided(string name, int? year)
    {
        _series.SearchResults = [new() { Name = "Another Show" }];
        _movies.SearchResults = [new RemoteSearchResult { Name = name, ProductionYear = year }];

        Assert.Equal(["Movie, Episode"], await ResolveAsync("Show/Show - S01E01.mkv"));
    }

    [Theory]
    [InlineData(2002, "Movie")]
    [InlineData(2006, "Movie, Episode")]
    public async Task Resolve_FileNamesYear_OnlineYearMayDifferByOne(int year, string expected)
    {
        _host.FileSystem.AddFile(EnrichmentHost.LibraryPath + "/Show/Show - S01E01 (2001).mkv");
        var (_, undecided) = await _host.IdentifyAsync(null);
        var movie = Assert.Single(Assert.Single(undecided).Candidates, c => c.Kind == MediaKind.Movie).Info;
        Assert.Equal(2001, movie.Year);
        _movies.SearchResults = [new() { Name = movie.Name, ProductionYear = year }];

        Assert.Equal([expected], await ResolveAsync("Show/Show - S01E01 (2001).mkv"));
    }

    [Fact]
    public async Task Resolve_OnlineProviderKnowsBoth_Undecided()
    {
        _series.SearchResults = [new() { Name = "Show" }];
        _movies.SearchResults = [new() { Name = "Show - S01E01" }];

        Assert.Equal(["Movie, Episode"], await ResolveAsync("Show/Show - S01E01.mkv"));
    }

    [Fact]
    public async Task Resolve_FilesOfOneSeries_SearchedOnce()
    {
        _series.SearchResults = [new() { Name = "Show" }];

        // The library itself is no evidence: everything is in it.
        Assert.Equal(["Episode", "Episode"], await ResolveAsync("Show S01E01.mkv", "Show S01E02.mkv"));
        Assert.Equal("Show", Assert.Single(_series.Searches).Name);
    }

    [Fact]
    public async Task Resolve_OnlineProvidersDisabled_Undecided()
    {
        _series.SearchResults = [new() { Name = "Show" }];
        var options = _host.CreateOptions(new ScanRefreshOptions { EnableRemoteProviders = false });

        Assert.Equal(["Movie, Episode"], await ResolveAsync(options, "Show/Show - S01E01.mkv"));
        Assert.Empty(_series.Searches);
    }

    [Fact]
    public async Task Resolve_NfoNamesType_DecidesAlone()
    {
        _host.AddText("Show/Show - S01E01.nfo", "<movie><title>A Movie</title></movie>");

        Assert.Equal(["Movie"], await ResolveAsync("Show/Show - S01E01.mkv"));
        Assert.Empty(_movies.Searches);
    }

    /// <summary>
    /// A decision stays, also if the folder looks different in the next scan.
    /// </summary>
    /// <param name="type">What the file is stored as.</param>
    /// <param name="expected">What it has to be.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData(typeof(Movie), "Movie")]
    [InlineData(typeof(Episode), "Episode")]
    public async Task Resolve_KnownFile_StaysWhatItIs(Type type, string expected)
    {
        var stored = (MediaBrowser.Controller.Entities.BaseItem)Activator.CreateInstance(type)!;
        stored.Id = Guid.NewGuid();
        _host.Library.Items.Add(stored);
        _host.FileSystem.AddFile(EnrichmentHost.LibraryPath + "/Show/Show - S01E01.mkv");
        var (context, results) = await _host.IdentifyAsync(null);
        var known = results[0] with { File = results[0].File with { KnownItemId = stored.Id } };

        var result = await _host.GetService<Scanner.Enrichment.Ambiguity.AmbiguityResolver>()
            .ResolveAsync(known, context, _host.CreateOptions(), TestContext.Current.CancellationToken);

        Assert.Equal(expected, Assert.Single(result.Candidates).Kind.ToString());
    }

    [Fact]
    public async Task Resolve_SearchFails_OtherProvidersStillDecide()
    {
        using var host = new EnrichmentHost([new BrokenProvider(), _series, _movies]);
        _series.SearchResults = [new() { Name = "Show" }];
        host.FileSystem.AddFile(EnrichmentHost.LibraryPath + "/Show/Show - S01E01.mkv");

        var (_, results) = await host.IdentifyAsync(null);

        Assert.Equal("Episode", Assert.Single(Assert.Single(results).Candidates).Kind.ToString());
        Assert.Single(host.Errors);
    }

    /// <summary>
    /// A wrong guess would otherwise stay in the library as a series without episodes.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task Scan_FileIsMovie_NoSeriesIsCreated()
    {
        _movies.SearchResults = [new() { Name = "Show - S01E01" }];
        _host.FileSystem.AddFile(EnrichmentHost.LibraryPath + "/Show/Show - S01E01.mkv");

        var items = await _host.ScanAsync(null);

        Assert.DoesNotContain(items, i => i.Item is Series or Season or Episode);
        Assert.False(Assert.Single(items, i => i.Item is Movie).IsUnidentified);
    }

    [Fact]
    public async Task Scan_Undecided_IsInLibraryWithoutMetadata()
    {
        _host.FileSystem.AddFile(EnrichmentHost.LibraryPath + "/Show/Show - S01E01.mkv");

        var items = await _host.ScanAsync(null);

        var item = Assert.Single(items, i => i.Source.File is not null);
        Assert.True(item.IsUnidentified);
        Assert.Equal("Show - S01E01", item.Item.Name);
        Assert.Empty(_movies.Lookups);
    }

    private Task<IEnumerable<string>> ResolveAsync(params string[] files) => ResolveAsync(null, files);

    private async Task<IEnumerable<string>> ResolveAsync(EnrichmentOptions? options, params string[] files)
    {
        Array.ForEach(files, f => _host.FileSystem.AddFile(EnrichmentHost.LibraryPath + "/" + f));
        var (_, results) = await _host.IdentifyAsync(null, options);
        return results.Select(r => string.Join(", ", r.Candidates.Select(c => c.Kind)));
    }

    private sealed class BrokenProvider : IRemoteMetadataProvider<Series, SeriesInfo>
    {
        public string Name => "Broken";

        public Task<MetadataResult<Series>> GetMetadata(SeriesInfo info, System.Threading.CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IEnumerable<RemoteSearchResult>> GetSearchResults(SeriesInfo searchInfo, System.Threading.CancellationToken cancellationToken)
            => throw new System.Net.Http.HttpRequestException("The service is down.");

        public Task<System.Net.Http.HttpResponseMessage> GetImageResponse(string url, System.Threading.CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
