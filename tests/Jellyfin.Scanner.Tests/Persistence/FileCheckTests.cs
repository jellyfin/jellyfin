using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Providers.MediaInfo;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Persistence;

/// <summary>
/// Stage 1 reads the size and dates of all files of a folder at once. The next stages take them from there: asking for each file again is
/// slow on a network share, and the file can be another one by then.
/// </summary>
[Collection(ServerHostTests.Name)]
public class FileCheckTests
{
    private const string First = "Dune (1984)/Dune (1984) - A.mkv";
    private const string Second = "Dune (1984)/Dune (1984) - B.mkv";

    private readonly ConcurrentQueue<string> _probes = new();
    private Action<string>? _probing;

    [Theory]
    [InlineData(CollectionType.tvshows, "Show/Season 1/Show S01E01.mkv", "Show/Season 1/Show S01E02.mkv")]
    [InlineData(CollectionType.movies, "Alien (1979)/Alien (1979).mkv", "Heat (1995)/Heat (1995).mkv")]
    [InlineData(CollectionType.movies, First, Second)]
    [InlineData(CollectionType.movies, "Dune (1984)/Dune (1984) part1.mkv", "Dune (1984)/Dune (1984) part2.mkv")]
    [InlineData(CollectionType.movies, "Alien (1979)/Alien (1979).mkv", "Alien (1979)/trailers/Teaser.mkv")]
    [InlineData(CollectionType.music, "Artist/Album/01 One.mp3", "Artist/Album/02 Two.mp3")]
    [InlineData(CollectionType.books, "Emma/Emma.epub", "Ulysses/Ulysses.epub")]
    [InlineData(CollectionType.homevideos, "Trip/Beach.mkv", "Trip/Hotel.jpg")]
    [InlineData(null, "Show/Season 1/Show S01E01.mkv", "Heat (1995)/Heat (1995).mkv")]
    public async Task ScannedFiles_AreNotCheckedAgain(CollectionType? type, params string[] files)
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Library", type, string.Join('\n', files)));
        var paths = files.Select(host.GetPath).ToHashSet(StringComparer.Ordinal);
        var root = host.GetPath(string.Empty).TrimEnd('/');
        var checks = new ConcurrentQueue<string>();
        host.FileSystem.Checking = p =>
        {
            if (paths.Contains(p))
            {
                checks.Enqueue(p[root.Length..]);
            }
        };

        await ScanAsync("first", ScanMode.Incremental);
        foreach (var path in paths)
        {
            host.FileSystem.AddFile(path, 5000, InMemoryFileSystem.Timestamp.AddDays(1));
        }

        await ScanAsync("changed", ScanMode.Incremental);
        await ScanAsync("full", ScanMode.Full);

        async Task ScanAsync(string name, ScanMode mode)
        {
            checks.Clear();
            await host.ScanAsync(mode);
            Assert.Equal(name + ":", name + ":" + string.Join(", ", checks.CountBy(c => c).Select(c => $" {c.Key} {c.Value}x")));
        }
    }

    // Such as one that is still being copied. What is stored has to be from before the probe, so that the next scan reads the file again.
    [Theory]
    [InlineData(First, "new")]
    [InlineData(Second, "new")]
    [InlineData(First, "changed")]
    [InlineData(Second, "changed")]
    [InlineData(First, "full")]
    [InlineData(Second, "full")]
    [InlineData(First, "refreshed")]
    [InlineData(Second, "refreshed")]
    public async Task FileThatChangesDuringTheProbe_IsProbedAgainByTheNextScan(string file, string state)
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Library", CollectionType.movies, $"{First}\n{Second}"), AddProbe);
        var path = host.GetPath(file);
        if (state != "new")
        {
            await host.ScanAsync();
        }

        if (state is "changed" or "refreshed")
        {
            host.FileSystem.AddFile(path, 2000, InMemoryFileSystem.Timestamp.AddDays(1));
        }

        _probing = p =>
        {
            if (p == path)
            {
                _probing = null;
                host.FileSystem.AddFile(p, 3000, InMemoryFileSystem.Timestamp.AddDays(2));
            }
        };
        await host.ScanAsync(state switch
        {
            "full" => new ScanRequest { Mode = ScanMode.Full },
            "refreshed" => new ScanRequest
            {
                Mode = ScanMode.MetadataOnly,
                ItemIds = [host.GetItems().Single(i => i.Path == host.GetPath(First)).Id],
                RefreshOptions = new ScanRefreshOptions { MetadataRefreshMode = MetadataRefreshMode.FullRefresh }
            },
            _ => new ScanRequest()
        });
        Assert.Null(_probing);

        _probes.Clear();
        await host.ScanAsync();
        Assert.Contains(path, _probes);

        // And then it is up to date.
        _probes.Clear();
        await host.ScanAsync();
        Assert.Empty(_probes);
    }

    private void AddProbe(IServiceCollection services)
    {
        var encoder = new Mock<IMediaEncoder>();
        encoder
            .Setup(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((MediaInfoRequest request, CancellationToken _) =>
            {
                _probes.Enqueue(request.MediaSource.Path);
                _probing?.Invoke(request.MediaSource.Path);
                return new MediaInfo
                {
                    Container = "mkv",
                    RunTimeTicks = TimeSpan.TicksPerHour,
                    MediaStreams = [new() { Type = MediaStreamType.Video, Width = 1920, Height = 1080 }]
                };
            });
        services.AddSingleton(encoder.Object);
        services.AddSingleton<IMetadataProvider, ProbeProvider>();
    }
}
