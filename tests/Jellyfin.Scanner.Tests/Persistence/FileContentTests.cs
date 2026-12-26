using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Aggregation;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Identification;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Providers.MediaInfo;
using MediaBrowser.XbmcMetadata.Providers;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Persistence;

/// <summary>
/// Stage 2 reads the tags of songs and NFO files to identify an item, and Stage 3 needs the rest of what is in them. Stage 3 would look for
/// these files on the disk, where they are not. So it only has their content if Stage 2 has passed it on.
/// </summary>
[Collection(ServerHostTests.Name)]
public class FileContentTests
{
    private const string Song = "Artist/Album/01 One.mp3";
    private const string Film = "Heat (1995)/Heat (1995).mkv";
    private const string FilmNfo = "Heat (1995)/Heat (1995).nfo";

    [Theory]
    [InlineData(ScanMode.ScanChanged)]
    [InlineData(ScanMode.ScanAll)]
    public async Task TagsOfASong_AreReadOnce(ScanMode mode)
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Music", CollectionType.music, Song), AddProviders);
        host.Songs[host.GetPath(Song)] = CreateSong("2001-05-06");
        await host.ScanAsync();

        Assert.Equal([host.GetPath(Song)], host.OpenedSongs);
        Assert.Equal(new DateTime(2001, 5, 6), host.GetItem<Audio>(Song).PremiereDate);

        host.Songs[host.GetPath(Song)] = CreateSong("2002-07-08");
        host.FileSystem.AddFile(host.GetPath(Song), 5000, InMemoryFileSystem.Timestamp.AddDays(1));
        host.OpenedSongs.Clear();
        await host.ScanAsync(mode);

        Assert.Equal([host.GetPath(Song)], host.OpenedSongs);
        Assert.Equal(new DateTime(2002, 7, 8), host.GetItem<Audio>(Song).PremiereDate);

        // Stage 2 only needs the year.
        static byte[] CreateSong(string date) => Id3Tag.Create(("TIT2", "One"), ("TALB", "Album"), ("TPE1", "Artist"), ("TDRC", date));
    }

    [Fact]
    public async Task NfoFiles_AreReadOnce()
    {
        // The number of an episode without a season folder is needed to find its season, before the rest of the file is looked at.
        const string Episode = "Show/Show S01E01.mkv";
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Mixed", null, $"{Film}\n{Episode}"), AddProviders);
        host.AddText(FilmNfo, "<movie><title>Heat</title><plot>A movie.</plot></movie>");
        host.AddText("Show/tvshow.nfo", "<tvshow><title>Show</title><plot>A series.</plot></tvshow>");
        host.AddText("Show/Show S01E01.nfo", "<episodedetails><title>Pilot</title><season>1</season><episode>1</episode><plot>An episode.</plot></episodedetails>");

        await host.ScanAsync();

        Assert.Equal("A movie.", host.GetItem<Movie>(Film).Overview);
        Assert.Equal("An episode.", host.GetItem<Episode>(Episode).Overview);
        Assert.Equal("A series.", host.GetItem<Series>("Show").Overview);
        Assert.Equal(new[] { FilmNfo, "Show/Show S01E01.nfo", "Show/tvshow.nfo" }.Select(host.GetPath).Order(StringComparer.Ordinal), host.OpenedTexts.Order(StringComparer.Ordinal));
    }

    // Otherwise nobody would notice the change: the item is saved after it.
    [Fact]
    public async Task NfoFileThatChangesDuringTheScan_IsNotTakenFromTheCache()
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, Film), AddProviders);
        host.AddText(FilmNfo, "<movie><title>Heat</title><plot>Old.</plot></movie>");

        // Stage 3 looks at the file before it reads it.
        host.FileSystem.Checking = p =>
        {
            if (p == host.GetPath(FilmNfo))
            {
                host.FileSystem.Checking = null;
                host.AddText(FilmNfo, "<movie><title>Heat</title><plot>New.</plot></movie>");
                host.FileSystem.AddFile(p, 100, DateTime.UtcNow.AddHours(1));
            }
        };
        await host.ScanAsync();
        Assert.Null(host.FileSystem.Checking);
        Assert.NotEqual("Old.", host.GetItem<Movie>(Film).Overview);

        await host.ScanAsync();
        Assert.Equal("New.", host.GetItem<Movie>(Film).Overview);
    }

    // The scan also looks at the files around a new one, and nobody takes what they contain.
    [Fact]
    public async Task ContentThatNobodyNeeds_IsReleasedWithTheLibrary()
    {
        var recorder = new ScopeRecorder();
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Shows", CollectionType.tvshows, "Show/Show S01E01.mkv\nShow/Show S01E02.mkv"), s =>
        {
            AddProviders(s);
            s.AddSingleton<IEnrichmentInterceptor>(recorder);
            s.AddSingleton<IScanAggregator>(recorder);
        });
        foreach (var number in new[] { 1, 2, 3 })
        {
            host.AddText($"Show/Show S01E0{number}.nfo", $"<episodedetails><season>1</season><episode>{number}</episode></episodedetails>");
        }

        await host.ScanAsync();
        host.AddFile("Show/Show S01E03.mkv", 5555);
        host.OpenedTexts.Clear();
        recorder.SizesAtTheEnd.Clear();
        await host.ScanAsync();

        Assert.Contains(host.GetPath("Show/Show S01E01.nfo"), host.OpenedTexts);
        Assert.Equal([0], recorder.SizesAtTheEnd);
    }

    private static void AddProviders(IServiceCollection services)
    {
        var encoder = new Mock<IMediaEncoder>();
        encoder
            .Setup(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MediaInfo { Container = "x", RunTimeTicks = TimeSpan.TicksPerHour, MediaStreams = [new() { Type = MediaStreamType.Audio }] });
        services.AddSingleton(encoder.Object);
        services.AddSingleton<IConfigurationManager>(p => p.GetRequiredService<IServerConfigurationManager>());
        services.AddSingleton<IMetadataProvider, ProbeProvider>();
        services.AddSingleton<IMetadataProvider, MovieNfoProvider>();
        services.AddSingleton<IMetadataProvider, SeriesNfoProvider>();
        services.AddSingleton<IMetadataProvider, EpisodeNfoProvider>();
    }

    private sealed class ScopeRecorder : IEnrichmentInterceptor, IScanAggregator
    {
        private volatile FileScanScope? _scope;

        public ConcurrentQueue<long> SizesAtTheEnd { get; } = new();

        public int Order => 0;

        public string Name => "Recorder";

        public ValueTask<EnrichedItem> InterceptAsync(EnrichedItem item, ScanContext context, EnrichmentOptions options, CancellationToken cancellationToken)
        {
            _scope = context.Scope;
            return ValueTask.FromResult(item);
        }

        public ValueTask<IReadOnlyList<PersistenceOperation>> AggregateSubtreeAsync(PersistencePlan plan, ScanRequest request, CancellationToken cancellationToken)
            => ValueTask.FromResult<IReadOnlyList<PersistenceOperation>>([]);

        public ValueTask<PersistencePlan?> CompleteScanAsync(ScanResult result, CancellationToken cancellationToken)
        {
            SizesAtTheEnd.Enqueue(((DefaultFileScanScope)_scope!).ContentSize);
            return ValueTask.FromResult<PersistencePlan?>(null);
        }
    }
}
