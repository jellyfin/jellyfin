using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Scanner.Aggregation;
using Jellyfin.Scanner.Identification;
using Jellyfin.Scanner.Orchestration.Pipeline;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Providers;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Enrichment;

/// <summary>
/// Files of a library without a type, which can be movies as well as episodes.
/// </summary>
[Collection(ServerHostTests.Name)]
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
        Assert.Equal(["Episode", "Episode"], await ResolveAsync("Files/Show - 1x01.mkv", "Files/Show - 1x02.mkv"));
        Assert.Empty(_series.Searches);
    }

    [Fact]
    public async Task Resolve_MovieFolderLooksLikeSeries_OnlineProviderKnowsMovie()
    {
        _movies.SearchResults = [new() { Name = "Show - 1x01" }];

        Assert.Equal(["Movie"], await ResolveAsync("Files/Show - 1x01.mkv"));
    }

    [Fact]
    public async Task Resolve_SingleEpisode_OnlineProviderKnowsSeries()
    {
        _series.SearchResults = [new() { Name = "SHOW" }];

        Assert.Equal(["Episode"], await ResolveAsync("Files/Show - 1x01.mkv"));
    }

    [Theory]
    [InlineData("Another Show", null)]
    [InlineData("Show", 1950)]
    public async Task Resolve_OnlineProviderKnowsOthersOnly_Undecided(string name, int? year)
    {
        _series.SearchResults = [new() { Name = "Another Show" }];
        _movies.SearchResults = [new RemoteSearchResult { Name = name, ProductionYear = year }];

        Assert.Equal(["Movie, Episode"], await ResolveAsync("Files/Show - 1x01.mkv"));
    }

    [Theory]
    [InlineData(2002, "Movie")]
    [InlineData(2006, "Movie, Episode")]
    public async Task Resolve_FileNamesYear_OnlineYearMayDifferByOne(int year, string expected)
    {
        _host.FileSystem.AddFile(EnrichmentHost.GetPath("Files/Show - 1x01 (2001).mkv"));
        var (_, undecided) = await _host.IdentifyAsync(null);
        var movie = Assert.Single(Assert.Single(undecided).Candidates, c => c.Kind == MediaKind.Movie).Info;
        Assert.Equal(2001, movie.Year);
        _movies.SearchResults = [new() { Name = movie.Name, ProductionYear = year }];

        Assert.Equal([expected], await ResolveAsync("Files/Show - 1x01 (2001).mkv"));
    }

    [Fact]
    public async Task Resolve_OnlineProviderKnowsBoth_Undecided()
    {
        _series.SearchResults = [new() { Name = "Show" }];
        _movies.SearchResults = [new() { Name = "Show - 1x01" }];

        Assert.Equal(["Movie, Episode"], await ResolveAsync("Files/Show - 1x01.mkv"));
    }

    [Fact]
    public async Task Resolve_FilesOfOneSeries_SearchedOnce()
    {
        _series.SearchResults = [new() { Name = "Show" }];

        // The library itself is no evidence: everything is in it.
        Assert.Equal(["Episode", "Episode"], await ResolveAsync("Show 1x01.mkv", "Show 1x02.mkv"));
        Assert.Equal("Show", Assert.Single(_series.Searches).Name);
    }

    [Fact]
    public async Task Resolve_OnlineProvidersDisabled_Undecided()
    {
        _series.SearchResults = [new() { Name = "Show" }];
        var options = _host.CreateOptions(new ScanRefreshOptions { EnableRemoteProviders = false });

        Assert.Equal(["Movie, Episode"], await ResolveAsync(options, "Files/Show - 1x01.mkv"));
        Assert.Empty(_series.Searches);
    }

    /// <summary>
    /// The libraries of a scan share its cache, but each asks the providers that are enabled in it.
    /// </summary>
    /// <param name="first">The provider of the library that is resolved first.</param>
    /// <param name="second">The provider of the other one.</param>
    /// <param name="isOneScan">Whether both are in one scan, or each in its own.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData("Movies", "Series", false)]
    [InlineData("Movies", "Series", true)]
    [InlineData("Series", "Movies", true)]
    public async Task Resolve_LibrariesWithOtherProviders_EachAsksItsOwn(string first, string second, bool isOneScan)
    {
        _movies.SearchResults = [new() { Name = "Show - 1x01" }];
        _series.SearchResults = [new() { Name = "Show" }];
        var scope = CreateScope();

        var results = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var provider in new[] { first, second })
        {
            results[provider] = await ResolveInLibraryAsync(provider, isOneScan ? scope : CreateScope(), [provider]);
        }

        Assert.Equal("Movie", results["Movies"]);
        Assert.Equal("Episode", results["Series"]);
    }

    [Fact]
    public async Task Resolve_LibrariesWithSameProvider_SearchedOnce()
    {
        _movies.SearchResults = [new() { Name = "Show - 1x01" }];
        var scope = CreateScope();

        Assert.Equal("Movie", await ResolveInLibraryAsync("First", scope, [_movies.Name]));
        Assert.Equal("Movie", await ResolveInLibraryAsync("Second", scope, [_movies.Name, _series.Name]));
        Assert.Single(_movies.Searches);
    }

    /// <summary>
    /// A provider names what it finds in the language that it is asked in.
    /// </summary>
    /// <param name="first">The language of the library that is resolved first.</param>
    /// <param name="second">The language of the other one.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData("de", "en")]
    [InlineData("en", "de")]
    public async Task Resolve_LibrariesWithOtherLanguages_EachAsksInItsOwn(string first, string second)
    {
        _movies.Search = info => info.MetadataLanguage == "de" ? [new() { Name = "Show - 1x01" }] : [new() { Name = "A Show" }];
        var scope = CreateScope();

        var results = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var language in new[] { first, second })
        {
            results[language] = await ResolveInLibraryAsync(language, scope, [_movies.Name, _series.Name], language);
        }

        Assert.Equal("Movie", results["de"]);
        Assert.Equal("Movie, Episode", results["en"]);
        Assert.Equal(2, _movies.Searches.Count);
    }

    [Fact]
    public async Task Resolve_NfoNamesType_DecidesAlone()
    {
        _host.AddText("Files/Show - 1x01.nfo", "<movie><title>A Movie</title></movie>");

        Assert.Equal(["Movie"], await ResolveAsync("Files/Show - 1x01.mkv"));
        Assert.Empty(_movies.Searches);
    }

    [Fact]
    public async Task Resolve_UnmistakableName_DecidesAlone()
    {
        Assert.Equal(["Episode"], await ResolveAsync("Files/Show - S01E01.mkv"));
        Assert.Empty(_series.Searches);
    }

    /// <summary>
    /// A decision stays, also if the folder looks different in the next scan. An item that was never refreshed can be a guess, so
    /// it is checked again. If that does not help, it stays what it is too.
    /// </summary>
    /// <param name="type">What the file is stored as.</param>
    /// <param name="isRefreshed">Whether the item was refreshed.</param>
    /// <param name="expected">What it has to be, the best guess first.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData(typeof(Movie), true, "Movie")]
    [InlineData(typeof(Episode), true, "Episode")]
    [InlineData(typeof(Movie), false, "Movie, Episode")]
    [InlineData(typeof(Episode), false, "Episode, Movie")]
    public async Task Resolve_KnownFile_StaysWhatItIs(Type type, bool isRefreshed, string expected)
    {
        var stored = (BaseItem)Activator.CreateInstance(type)!;
        stored.Id = Guid.NewGuid();
        stored.DateLastRefreshed = isRefreshed ? DateTime.UtcNow : default;
        _host.Library.Items.Add(stored);
        _host.FileSystem.AddFile(EnrichmentHost.GetPath("Files/Show - 1x01.mkv"));
        var (context, results) = await _host.IdentifyAsync(null);
        var file = results[0].File with { KnownItemId = stored.Id };
        var known = await _host.GetService<ClassificationRunner>().ClassifyAsync(file, context, TestContext.Current.CancellationToken);

        var result = await _host.GetService<Scanner.Enrichment.Ambiguity.AmbiguityResolver>()
            .ResolveAsync(known!, context, _host.CreateOptions(), TestContext.Current.CancellationToken);

        Assert.Equal(expected, string.Join(", ", result.Candidates.Select(c => c.Kind)));
        Assert.Equal(result.Candidates[0], result.Best);
    }

    [Fact]
    public async Task Resolve_SearchFails_OtherProvidersStillDecide()
    {
        using var host = new EnrichmentHost([new BrokenProvider(), _series, _movies]);
        _series.SearchResults = [new() { Name = "Show" }];
        host.FileSystem.AddFile(EnrichmentHost.GetPath("Files/Show - 1x01.mkv"));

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
        _movies.SearchResults = [new() { Name = "Show - 1x01" }];
        _host.FileSystem.AddFile(EnrichmentHost.GetPath("Files/Show - 1x01.mkv"));

        var items = await _host.ScanAsync(null);

        Assert.DoesNotContain(items, i => i.Item is Series or Season or Episode);
        Assert.False(Assert.Single(items, i => i.Item is Movie).IsUnidentified);
    }

    [Fact]
    public async Task Scan_Undecided_IsInLibraryWithoutMetadata()
    {
        _host.FileSystem.AddFile(EnrichmentHost.GetPath("Files/Show - 1x01.mkv"));

        var items = await _host.ScanAsync(null);

        var item = Assert.Single(items, i => i.Source.File is not null);
        Assert.True(item.IsUnidentified);
        Assert.Equal("Show - 1x01", item.Item.Name);
        Assert.Empty(_movies.Lookups);
    }

    private Task<IEnumerable<string>> ResolveAsync(params string[] files) => ResolveAsync(null, files);

    private async Task<IEnumerable<string>> ResolveAsync(EnrichmentOptions? options, params string[] files)
    {
        Array.ForEach(files, f => _host.FileSystem.AddFile(EnrichmentHost.GetPath(f)));
        var (_, results) = await _host.IdentifyAsync(null, options);
        return results.Select(r => string.Join(", ", r.Candidates.Select(c => c.Kind)));
    }

    private FileScanScope CreateScope() => _host.GetService<FileScanScopeFactory>().Create(Guid.NewGuid());

    /// <summary>
    /// Resolves the same file in a library of its own.
    /// </summary>
    private async Task<string> ResolveInLibraryAsync(string library, FileScanScope scope, string[] providers, string? language = null)
    {
        var path = EnrichmentHost.GetPath(library);
        _host.FileSystem.AddDirectory(path);
        _host.FileSystem.AddFile(Path.Combine(path, "Files", "Show - 1x01.mkv"));
        var options = new LibraryOptions
        {
            PathInfos = [new MediaPathInfo(path)],
            PreferredMetadataLanguage = language,
            TypeOptions = [Enable(nameof(Movie), _movies.Name), Enable(nameof(Series), _series.Name)]
        };

        // The server finds them through the folders above the item.
        _host.Library.Mock
            .Setup(m => m.GetLibraryOptions(It.Is<BaseItem>(i => i.Path != null && i.Path.StartsWith(path + Path.DirectorySeparatorChar, StringComparison.Ordinal))))
            .Returns(options);
        var root = new LibraryScanRoot { LibraryId = Guid.NewGuid(), Path = path, LibraryOptions = options };
        var context = new ScanContext(new ScanRequest(), root, scope, new DirectoryService(_host.FileSystem));

        var results = await _host.IdentifyRootAsync(context, EnrichmentSettings.Create(context));

        return string.Join(", ", Assert.Single(results).Candidates.Select(c => c.Kind));

        TypeOptions Enable(string type, string name) => new() { Type = type, MetadataFetchers = providers.Contains(name) ? [name] : [] };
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
