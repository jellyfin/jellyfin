using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Persistence.Deletion;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.MediaInfo;
using MediaBrowser.Providers.MediaInfo;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Persistence;

[Collection(ServerHostTests.Name)]
public class VersionTests
{
    private const string First = "Dune (1984)/Dune (1984) - A.mkv";
    private const string Second = "Dune (1984)/Dune (1984) - B.mkv";
    private const string Third = "Dune (1984)/Dune (1984) - C.mkv";
    private const string Unrelated = "Alien (1979)/Alien (1979).mkv";

    private readonly ConcurrentQueue<string> _probes = new();
    private MediaInfo _media = Create(1080);
    private string? _brokenPath;

    [Fact]
    public async Task Versions_AreItemsOfTheirOwn()
    {
        await using var host = await CreateAsync(First, Second);

        var primary = host.GetItem<Movie>(First);
        var version = host.GetItem<Movie>(Second);
        Assert.Equal([version.Path], primary.LocalAlternateVersions);
        Assert.Equal((primary.Id, primary.Id, primary.ParentId), (version.OwnerId, version.PrimaryVersionId, version.ParentId));
        Assert.Equal((primary.Name, primary.PresentationUniqueKey, 1001L), (version.Name, version.PresentationUniqueKey, version.Size));
        Assert.Equal([version.Id], host.LibraryManager.GetLocalAlternateVersionIds(primary));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(CollectionType.tvshows)]
    public async Task EpisodeVersions_HoldTheSameEpisodes(CollectionType? type)
    {
        const string Single = "Show/Show S01E01.mkv";
        const string Combined = "Show/Show S01E01-E02 - 1080p.mkv";
        const string Version = "Show/Show S01E01-E02 - 720p.mkv";
        await using var host = await CreateAsync(type, "Show/tvshow.nfo", Single, Combined, Version);

        var single = host.GetItem<Episode>(Single);
        var combined = host.GetItem<Episode>(Combined);
        var version = host.GetItem<Episode>(Version);
        Assert.Empty(single.LocalAlternateVersions);
        Assert.Equal([version.Path], combined.LocalAlternateVersions);
        Assert.Equal(combined.Id, version.PrimaryVersionId);
        Assert.Equal(
            [(1, null), (1, 2), (1, 2)],
            new[] { single, combined, version }.Select(e => (e.IndexNumber, e.IndexNumberEnd)));
    }

    [Theory]
    [InlineData("-4K")]
    [InlineData("-x265")]
    [InlineData("-10bit")]
    public async Task EpisodeVersion_CanHaveALabelWithANumber(string label)
    {
        await using var host = await CreateAsync(CollectionType.tvshows, "Show/Season 1/Show S01E01.mkv", $"Show/Season 1/Show S01E01{label}.mkv");

        var primary = host.GetItem<Episode>("Show/Season 1/Show S01E01.mkv");
        var version = host.GetItem<Episode>($"Show/Season 1/Show S01E01{label}.mkv");
        Assert.Equal((primary.Id, 1, null), (version.PrimaryVersionId, version.IndexNumber, version.IndexNumberEnd));
        Assert.Equal((1, null), (primary.IndexNumber, primary.IndexNumberEnd));
    }

    [Fact]
    public async Task Parts_AreVideosWithTheIdTheServerExpects()
    {
        await using var host = await CreateAsync("Kill Bill (2003)/Kill Bill (2003)-cd1.avi", "Kill Bill (2003)/Kill Bill (2003)-cd2.avi");

        var primary = host.GetItem<Movie>("Kill Bill (2003)/Kill Bill (2003)-cd1.avi");
        var part = host.GetItem<Video>("Kill Bill (2003)/Kill Bill (2003)-cd2.avi");
        Assert.Equal((primary.Id, null), (part.OwnerId, part.PrimaryVersionId));
        Assert.Equal([part.Id], primary.GetAdditionalPartIds());
    }

    [Fact]
    public async Task RemovedVersion_LeavesPrimary()
    {
        await using var host = await CreateAsync(First, Second, Third);
        var primary = host.GetItem<Movie>(First);
        AddToCollection(host, host.GetItem<Movie>(Second));

        host.Remove(Second);
        await host.ScanAsync();

        Assert.Equal([primary.Id, host.GetItem<Movie>(Third).Id], GetMovies(host).Select(m => m.Id));
        Assert.Equal([host.GetPath(Third)], host.GetItem<Movie>(First).LocalAlternateVersions);
        Assert.Equal(primary.Id, GetCollectedId(host));
    }

    [Fact]
    public async Task RemovedPart_LeavesPrimary()
    {
        await using var host = await CreateAsync("Kill Bill (2003)/Kill Bill (2003)-cd1.avi", "Kill Bill (2003)/Kill Bill (2003)-cd2.avi");

        host.Remove("Kill Bill (2003)/Kill Bill (2003)-cd2.avi");
        await host.ScanAsync();

        Assert.Empty(Assert.IsType<Movie>(Assert.Single(host.GetItems())).AdditionalParts);
    }

    [Fact]
    public async Task RemovedPrimary_IsReplacedByVersion()
    {
        await using var host = await CreateAsync(First, Second, Third, "Dune (1984)/Dune (1984)-trailer.mkv");
        var ids = GetMovies(host).Select(m => m.Id).ToList();
        AddToCollection(host, host.GetItem<Movie>(First));

        host.Remove(First);
        await host.ScanAsync();

        var primary = host.GetItem<Movie>(Second);
        var version = host.GetItem<Movie>(Third);
        Assert.Equal(ids.Skip(1), GetMovies(host).Select(m => m.Id));
        Assert.Equal((null, Guid.Empty), (primary.PrimaryVersionId, primary.OwnerId));
        Assert.Equal([version.Path], primary.LocalAlternateVersions);
        Assert.Equal((primary.Id, primary.Id, primary.PresentationUniqueKey), (version.PrimaryVersionId, version.OwnerId, version.PresentationUniqueKey));
        Assert.Equal(primary.Id, Assert.Single(host.GetItems().OfType<Trailer>()).OwnerId);
        Assert.Equal(primary.Id, GetCollectedId(host));
    }

    // The remaining version is stored as the main one before the scan has looked for the deleted file everywhere.
    [Theory]
    [InlineData(ScanMode.ScanChanged, Second, "Dune (1984)/Dune (1984) - A2.mkv")]
    [InlineData(ScanMode.ScanAll, Second, "Dune (1984)/Dune (1984) - A2.mkv")]
    [InlineData(ScanMode.ScanAll, Second)]
    [InlineData(ScanMode.ScanAll, Second, null, Third)]
    [InlineData(ScanMode.ScanChanged, "Show/Season 1/Show S01E01 - B.mkv", "Show/Season 1/Show S01E01 - A2.mkv")]
    [InlineData(ScanMode.ScanAll, "Show/Season 1/Show S01E01 - B.mkv", "Show/Season 1/Show S01E01 - A2.mkv")]
    [InlineData(ScanMode.ScanAll, "Show/Season 1/Show S01E01 - B.mkv")]
    public async Task RemovedPrimary_IsReplacedByWhatWasStoredBefore(ScanMode mode, string version, string? added = null, params string[] others)
    {
        var first = version.Replace("- B", "- A", StringComparison.Ordinal);
        await using var host = await CreateAsync(version == Second ? CollectionType.movies : CollectionType.tvshows, [first, version, .. others]);
        AddToCollection(host, GetVideo(host, first));
        await host.SetPlayedAsync(GetVideo(host, first));

        host.Remove(first);
        if (added is not null)
        {
            host.AddFile(added, 4711);
        }

        await host.ScanAsync(mode);

        var primary = GetVideo(host, added ?? version);
        Assert.Equal((null, Guid.Empty), (primary.PrimaryVersionId, primary.OwnerId));
        Assert.All(host.GetItems().OfType<Video>().Where(v => !v.Id.Equals(primary.Id)), v => Assert.Equal((primary.Id, primary.Id), (v.PrimaryVersionId, v.OwnerId)));
        Assert.Equal(primary.Id, GetCollectedId(host));
        Assert.True(host.IsPlayed(primary));
        Assert.Single(await host.ScanAsync(), r => r.Plan.IsEmpty);
    }

    [Theory]
    [InlineData(ScanMode.ScanChanged)]
    [InlineData(ScanMode.ScanAll)]
    public async Task RemovedPrimaryAndVersion_AreReplacedByTheLastOne(ScanMode mode)
    {
        await using var host = await CreateAsync(First, Second, Third, Unrelated);
        AddLinks<Playlist>(host, First, Unrelated, Second);

        host.Remove(First);
        host.Remove(Second);
        await host.ScanAsync(mode);

        Assert.Equal([Third, Unrelated, Third], GetLinks(host, host.GetItems().OfType<Playlist>().Single()));
    }

    // A user linked it by hand. It was never the main one, so it does not become that now.
    [Theory]
    [InlineData(ScanMode.ScanChanged)]
    [InlineData(ScanMode.ScanAll)]
    public async Task RemovedPrimary_LeavesLinkedVersionToTheLocalOne(ScanMode mode)
    {
        await using var host = await CreateAsync(First, Second, Unrelated);
        var primary = host.GetItem<Movie>(First);
        var linked = host.GetItem<Movie>(Unrelated);
        linked.SetPrimaryVersionId(primary.Id);
        primary.LinkedAlternateVersions = [new LinkedChild { ItemId = linked.Id, Type = LinkedChildType.LinkedAlternateVersion }];
        host.Save(linked, primary);

        host.Remove(First);
        await host.ScanAsync(mode);

        var local = host.GetItem<Movie>(Second);
        Assert.Null(local.PrimaryVersionId);
        Assert.Equal(local.Id, host.GetItem<Movie>(Unrelated).PrimaryVersionId);
        Assert.Equal(linked.Id, Assert.Single(local.LinkedAlternateVersions).ItemId);
    }

    [Fact]
    public async Task MovieThatBecomesVersion_GivesEverythingToNewPrimary()
    {
        await using var host = await CreateAsync(Second, "Dune (1984)/Dune (1984)-trailer.mkv");
        var before = host.GetItem<Movie>(Second);
        AddToCollection(host, before);
        await host.SetPlayedAsync(before);

        host.AddFile(First, 4711);
        await host.ScanAsync();

        var primary = host.GetItem<Movie>(First);
        var version = host.GetItem<Movie>(Second);
        Assert.Equal((before.Id, primary.Id, primary.Id), (version.Id, version.PrimaryVersionId, version.OwnerId));
        Assert.Null(primary.PrimaryVersionId);
        Assert.Equal(primary.Id, Assert.Single(host.GetItems().OfType<Trailer>()).OwnerId);
        Assert.Equal(primary.Id, GetCollectedId(host));
        Assert.True(host.IsPlayed(primary));
        Assert.True(host.IsPlayed(version));
    }

    // The version that stays is an item of its own from then on, also if the other one becomes a version of something else.
    [Theory]
    [InlineData(First, Second, "Abc (1990)/Abc (1990).mkv")]
    [InlineData(First, Second, "Zed (1990)/Zed (1990).mkv")]
    [InlineData(First, Second, "Alien (1979)/Alien (1979) - 4K.mkv")]
    [InlineData("Show/Season 1/Show S01E01 - A.mkv", "Show/Season 1/Show S01E01 - B.mkv", "Show/Season 2/Show S02E05.mkv")]
    public async Task PrimaryMovedAway_LeavesTheOtherVersions(string first, string second, string target)
    {
        var third = second.Replace("- B", "- C", StringComparison.Ordinal);
        await using var host = await CreateAsync(first == First ? CollectionType.movies : CollectionType.tvshows, first, second, third, Unrelated);
        var (movedId, leftId) = (GetVideo(host, first).Id, GetVideo(host, second).Id);

        host.Move(first, target);
        await host.ScanAsync();

        var left = GetVideo(host, second);
        Assert.Equal((leftId, null, Guid.Empty), (left.Id, left.PrimaryVersionId, left.OwnerId));
        Assert.Equal([host.GetPath(third)], left.LocalAlternateVersions);
        Assert.Equal((leftId, leftId), (GetVideo(host, third).PrimaryVersionId, GetVideo(host, third).OwnerId));
        var moved = GetVideo(host, target);
        Assert.Equal((movedId, 0), (moved.Id, moved.LocalAlternateVersions.Length));
        Assert.NotEqual(leftId, moved.PrimaryVersionId);
        AssertLinksMatchVersions(host);
        Assert.Single(await host.ScanAsync(), r => r.Plan.IsEmpty);
    }

    [Theory]
    [InlineData(First, Second, "Abc (1990)/Abc (1990).mkv")]
    [InlineData(First, Second, "Zed (1990)/Zed (1990).mkv")]
    [InlineData(First, Second, "Alien (1979)/Alien (1979) - 4K.mkv")]
    [InlineData("Show/Season 1/Show S01E01 - A.mkv", "Show/Season 1/Show S01E01 - B.mkv", "Show/Season 2/Show S02E05.mkv")]
    public async Task VersionMovedAway_IsNoLongerListed(string first, string second, string target)
    {
        var third = second.Replace("- B", "- C", StringComparison.Ordinal);
        await using var host = await CreateAsync(first == First ? CollectionType.movies : CollectionType.tvshows, first, second, third, Unrelated);
        var movedId = GetVideo(host, second).Id;

        host.Move(second, target);
        await host.ScanAsync();

        Assert.Equal([host.GetPath(third)], GetVideo(host, first).LocalAlternateVersions);
        var moved = GetVideo(host, target);
        Assert.Equal(movedId, moved.Id);
        Assert.NotEqual(GetVideo(host, first).Id, moved.PrimaryVersionId);
        AssertLinksMatchVersions(host);
        Assert.Single(await host.ScanAsync(), r => r.Plan.IsEmpty);
    }

    // The trailer stays next to the version that is left, so it belongs to that one.
    [Fact]
    public async Task PrimaryMovedAway_LeavesItsTrailer()
    {
        await using var host = await CreateAsync(First, Second, "Dune (1984)/Dune (1984)-trailer.mkv");

        host.Move(First, "Zed (1990)/Zed (1990).mkv");
        await host.ScanAsync();

        Assert.Equal(host.GetItem<Movie>(Second).Id, Assert.Single(host.GetItems().OfType<Trailer>()).OwnerId);
    }

    // The server keeps a downloaded poster in a folder of the item, which is deleted together with it.
    [Theory]
    [InlineData(ScanMode.ScanChanged)]
    [InlineData(ScanMode.ScanAll)]
    public async Task RemovedPrimary_LeavesThePosterToTheVersion(ScanMode mode)
    {
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Library", CollectionType.movies, First + "\n" + Second), s =>
        {
            AddProbe(s);
            s.AddSingleton<IEnrichmentInterceptor, PosterDownloader>();
        });
        host.AddFile(Second, 1001);
        host.GetService<ItemFileCleaner>().DeleteFolder = host.FileSystem.Remove;
        await host.ScanAsync();
        var folders = GetMovies(host).Select(m => (Id: m.Id.ToString("N"), Poster: m.GetImagePath(ImageType.Primary, 0))).ToList();
        Assert.All(folders, f => Assert.Contains(f.Id, f.Poster, StringComparison.Ordinal));

        host.Remove(First);
        await host.ScanAsync(mode);

        var poster = host.GetItem<Movie>(Second).GetImagePath(ImageType.Primary, 0);
        Assert.True(host.FileSystem.FileExists(poster), poster);
        Assert.False(host.FileSystem.FileExists(folders[0].Poster));
    }

    // A playlist can have the same movie several times.
    [Fact]
    public async Task RemovedPrimary_IsReplacedEverywhereInPlaylist()
    {
        await using var host = await CreateAsync(First, Second, Unrelated);
        AddLinks<Playlist>(host, First, Unrelated, First);

        host.Remove(First);
        await host.ScanAsync();

        Assert.Equal([Second, Unrelated, Second], GetLinks(host, host.GetItems().OfType<Playlist>().Single()));
    }

    [Fact]
    public async Task MovieThatBecomesVersion_IsReplacedEverywhereInPlaylist()
    {
        await using var host = await CreateAsync(Second, Unrelated);
        AddLinks<Playlist>(host, Second, Unrelated, Second);

        host.AddFile(First, 4711);
        await host.ScanAsync();

        Assert.Equal([First, Unrelated, First], GetLinks(host, host.GetItems().OfType<Playlist>().Single()));
    }

    // A third movie in the folder kept them apart. The one that becomes a version is no longer listed itself.
    [Fact]
    public async Task MoviesThatBecomeVersions_AreCollectedOnce()
    {
        const string Other = "Dune (1984)/Making of.mkv";
        await using var host = await CreateAsync(First, Second, Other, Unrelated);
        AddLinks<BoxSet>(host, First, Unrelated, Second);
        AddLinks<Playlist>(host, First, Unrelated, Second);

        host.Remove(Other);
        await host.ScanAsync();

        Assert.Equal(host.GetItem<Movie>(First).Id, host.GetItem<Movie>(Second).PrimaryVersionId);
        Assert.Equal([First, Unrelated], GetLinks(host, host.GetItems().OfType<BoxSet>().Single()));
        Assert.Equal([First, Unrelated, First], GetLinks(host, host.GetItems().OfType<Playlist>().Single()));
    }

    // The server keeps what it used in memory, and whoever edits it saves all of its links again.
    [Fact]
    public Task RemovedPrimary_IsReplacedInLoadedPlaylist() => AssertLoadedLinksFollowAsync<Playlist>();

    [Fact]
    public Task RemovedPrimary_IsReplacedInLoadedCollection() => AssertLoadedLinksFollowAsync<BoxSet>();

    [Fact]
    public async Task MovedVersions_KeepTheirIds()
    {
        await using var host = await CreateAsync(First, Second);
        var ids = GetMovies(host).Select(m => m.Id).ToList();

        host.Move("Dune (1984)", "Scifi/Dune (1984)");
        await host.ScanAsync();

        Assert.Equal(ids, GetMovies(host).Select(m => m.Id));
        var primary = host.GetItem<Movie>("Scifi/" + First);
        Assert.Equal([host.GetPath("Scifi/" + Second)], primary.LocalAlternateVersions);
        Assert.Equal(primary.Id, host.GetItem<Movie>("Scifi/" + Second).PrimaryVersionId);
        Assert.Single(await host.ScanAsync(), r => r.Plan.IsEmpty);
    }

    // The movie it now belongs to did not change itself. The file was a movie, or a version of another one.
    [Theory]
    [InlineData("Arrakis (1984)/Arrakis (1984).mkv")]
    [InlineData("Arrakis (1984)/Arrakis (1984) - B.mkv", "Arrakis (1984)/Arrakis (1984) - A.mkv")]
    public async Task FileMovedToAnotherMovie_KeepsItsItem(string oldPath, params string[] others)
    {
        await using var host = await CreateAsync([First, Unrelated, oldPath, .. others]);
        var before = host.GetItem<Movie>(oldPath);
        await host.SetPlayedAsync(before);
        AddLinks<Playlist>(host, oldPath, Unrelated);

        host.Move(oldPath, Second);
        await host.ScanAsync();

        var version = host.GetItem<Movie>(Second);
        Assert.Equal((before.Id, host.GetItem<Movie>(First).Id), (version.Id, version.PrimaryVersionId));
        Assert.True(host.IsPlayed(version));
        Assert.Equal((0, 1, 0), (host.LastScan!.ItemsAdded, host.LastScan.ItemsMoved, host.LastScan.ItemsRemoved));
        Assert.DoesNotContain("gone", GetLinks(host, host.GetItems().OfType<Playlist>().Single()));
        Assert.Equal(2, host.GetItems().OfType<Playlist>().Single().LinkedChildren.Length);
        Assert.Single(await host.ScanAsync(), r => r.Plan.IsEmpty);
    }

    [Fact]
    public async Task LinkedVersions_SurviveMoveAndRemovalOfPrimary()
    {
        const string Other = "Dune Extended (1984)/Dune Extended (1984).mkv";
        await using var host = await CreateAsync(First, Other);
        var primary = host.GetItem<Movie>(First);
        var linked = host.GetItem<Movie>(Other);
        linked.SetPrimaryVersionId(primary.Id);
        primary.LinkedAlternateVersions = [new LinkedChild { ItemId = linked.Id, Type = LinkedChildType.LinkedAlternateVersion }];
        host.Save(linked, primary);

        host.Move("Dune (1984)", "Scifi/Dune (1984)");
        await host.ScanAsync();
        Assert.Equal(linked.Id, Assert.Single(host.GetItem<Movie>("Scifi/" + First).LinkedAlternateVersions).ItemId);

        host.Remove("Scifi");
        await host.ScanAsync();
        Assert.Null(host.GetItem<Movie>(Other).PrimaryVersionId);
    }

    [Fact]
    public async Task NewVersionsAndParts_AreStoredWithWhatTheProbeFound()
    {
        const string Part = "Kill Bill (2003)/Kill Bill (2003)-cd2.avi";
        await using var host = await CreateAsync(First, Second, "Kill Bill (2003)/Kill Bill (2003)-cd1.avi", Part);

        Assert.Equal(host.GetItems().Select(i => i.Path).Order(), _probes.Order());
        foreach (var item in new[] { host.GetItem<Movie>(Second), host.GetItem<Video>(Part) })
        {
            Assert.Equal((TimeSpan.TicksPerHour, 1920, 1080, "mkv"), (item.RunTimeTicks, item.Width, item.Height, item.Container));
            Assert.Equal([MediaStreamType.Video, MediaStreamType.Audio], GetStreams(host, item).Select(s => s.Type));
            Assert.False(item.IsLocked);
        }

        // The title in the file is not used.
        Assert.Equal(host.GetItem<Movie>(First).Name, host.GetItem<Movie>(Second).Name);

        _probes.Clear();
        Assert.Single(await host.ScanAsync(), r => r.Plan.IsEmpty);
        Assert.Empty(_probes);
    }

    [Fact]
    public async Task ChangedVersion_IsProbedAlone()
    {
        await using var host = await CreateAsync(First, Second, Third);
        _probes.Clear();
        _media = Create(720);
        host.AddFile(Second, 2);

        var result = (await host.ScanAsync())[0];

        Assert.Equal([host.GetPath(Second)], _probes);
        var version = result.Plan.Operations.Single(o => o.Item!.Path == host.GetPath(Second));
        Assert.Equal((PersistenceOperationKind.Update, true, true), (version.Kind, version.Source!.WasProbed, version.Source.WasFileModified));
        Assert.Contains(result.Plan.FollowUpJobs, j => j.ItemId.Equals(version.ItemId));
        var stored = host.GetItem<Movie>(Second);
        Assert.Equal((2L, 720), (stored.Size, stored.Height));
        Assert.Equal(720, GetStreams(host, stored)[0].Height);
        Assert.Equal(1080, host.GetItem<Movie>(Third).Height);
    }

    [Fact]
    public async Task SubtitleOfVersion_BecomesItsStream()
    {
        await using var host = await CreateAsync(First, Second);
        _probes.Clear();
        host.AddFile("Dune (1984)/Dune (1984) - B.de.srt");

        await host.ScanAsync();

        Assert.DoesNotContain(host.GetPath(First), _probes);
        Assert.Equal([host.GetPath("Dune (1984)/Dune (1984) - B.de.srt")], GetStreams(host, host.GetItem<Movie>(Second)).Where(s => s.IsExternal).Select(s => s.Path));
        Assert.DoesNotContain(GetStreams(host, host.GetItem<Movie>(First)), s => s.IsExternal);

        _probes.Clear();
        Assert.Single(await host.ScanAsync(), r => r.Plan.IsEmpty);
        Assert.Empty(_probes);
    }

    [Theory]
    [InlineData(MetadataRefreshMode.Default, 0)]
    [InlineData(MetadataRefreshMode.FullRefresh, 2)]
    public async Task RefreshOfPrimary_ProbesVersionsOnlyIfForced(MetadataRefreshMode mode, int probes)
    {
        await using var host = await CreateAsync(First, Second);
        _probes.Clear();

        await host.ScanAsync(new ScanRequest
        {
            Mode = ScanMode.EnrichMetadata,
            ItemIds = [host.GetItem<Movie>(First).Id],
            RefreshOptions = new ScanRefreshOptions { MetadataRefreshMode = mode }
        });

        Assert.Equal(probes, _probes.Count);
        Assert.Equal(2, GetStreams(host, host.GetItem<Movie>(Second)).Count);
    }

    /// <summary>
    /// The file is in the library like the others, and every scan tries it again until it can be read.
    /// </summary>
    /// <param name="isNew">Whether the file is new, or was stored before and changed.</param>
    /// <returns>A task.</returns>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BrokenVersion_DoesNotAffectOthersAndIsTriedAgain(bool isNew)
    {
        await using var host = isNew ? await CreateAsync(First) : await CreateAsync(First, Second, Third);
        _brokenPath = host.GetPath(Second);
        host.AddFile(Second, 2);
        host.AddFile(Third, 3);

        await ScanAsync();
        await ScanAsync();

        Assert.Equal(1080, host.GetItem<Movie>(Third).Height);
        Assert.Equal(isNew ? 0 : 2, GetStreams(host, host.GetItem<Movie>(Second)).Count);
        Assert.Equal(2, _probes.Count(p => p == _brokenPath) - (isNew ? 0 : 1));

        _brokenPath = null;
        await ScanAsync();
        Assert.Equal((2L, 1080), (host.GetItem<Movie>(Second).Size, host.GetItem<Movie>(Second).Height));
        Assert.Equal(2, GetStreams(host, host.GetItem<Movie>(Second)).Count);

        _probes.Clear();
        await ScanAsync();
        Assert.Empty(_probes);

        // Not the method of the host, which takes every logged error for a failure.
        async Task ScanAsync() => Assert.Equal(ScanStatus.Completed, (await host.Scanner.RunAsync(new ScanRequest { Mode = ScanMode.ScanChanged }, null, TestContext.Current.CancellationToken)).Status);
    }

    private static MediaInfo Create(int height) => new()
    {
        Container = "mkv",
        Name = "Title from the file",
        RunTimeTicks = TimeSpan.TicksPerHour,
        MediaStreams = [new() { Type = MediaStreamType.Video, Width = 1920, Height = height }, new() { Type = MediaStreamType.Audio }]
    };

    private static IReadOnlyList<MediaStream> GetStreams(PersistenceHost host, BaseItem item)
        => host.GetService<IMediaStreamRepository>().GetMediaStreams(new MediaStreamQuery { ItemId = item.Id });

    private static Movie[] GetMovies(PersistenceHost host) => host.GetItems().OfType<Movie>().OrderBy(m => m.Path, StringComparer.Ordinal).ToArray();

    // The database has the versions twice: as a list of paths and as links.
    private static void AssertLinksMatchVersions(PersistenceHost host)
    {
        using var context = host.CreateDbContext();
        var links = context.LinkedChildren.Where(l => l.ChildType == Jellyfin.Database.Implementations.Entities.LinkedChildType.LocalAlternateVersion).Select(l => new { l.ParentId, l.ChildId }).ToList();
        Assert.Equal(
            host.GetItems().OfType<Video>().Where(v => v.PrimaryVersionId is not null).Select(v => (v.PrimaryVersionId!.Value, v.Id)).Order(),
            links.Select(l => (l.ParentId, l.ChildId)).Order());
    }

    private static Video GetVideo(PersistenceHost host, string file) => host.GetItems().OfType<Video>().Single(v => v.Path == host.GetPath(file));

    private static void AddToCollection(PersistenceHost host, BaseItem item)
        => host.Save(new BoxSet { Id = Guid.NewGuid(), Name = "List", LinkedChildren = [new LinkedChild { ItemId = item.Id, Type = LinkedChildType.Manual }] });

    private static T AddLinks<T>(PersistenceHost host, params string[] files)
        where T : Folder, new()
    {
        var item = new T { Id = Guid.NewGuid(), Name = "List", LinkedChildren = files.Select(f => new LinkedChild { ItemId = host.GetItem<Movie>(f).Id, Type = LinkedChildType.Manual }).ToArray() };
        host.Save(item);
        return item;
    }

    private static IEnumerable<string> GetLinks(PersistenceHost host, Folder item)
    {
        var files = host.GetItems().OfType<Movie>().ToDictionary(m => m.Id, m => System.IO.Path.GetRelativePath(host.Library.RootPath, m.Path).Replace('\\', '/'));
        return item.LinkedChildren.Select(l => files.GetValueOrDefault(l.ItemId!.Value, "gone"));
    }

    private static Guid? GetCollectedId(PersistenceHost host) => Assert.Single(host.GetItems().OfType<BoxSet>().Single().LinkedChildren).ItemId;

    private async Task AssertLoadedLinksFollowAsync<T>()
        where T : Folder, new()
    {
        await using var host = await CreateAsync(First, Second, Unrelated);
        var id = AddLinks<T>(host, First, Unrelated).Id;
        Assert.Equal([First, Unrelated], GetLinks(host, (Folder)host.LibraryManager.GetItemById(id)!));

        host.Remove(First);
        await host.ScanAsync();

        var loaded = (Folder)host.LibraryManager.GetItemById(id)!;
        Assert.Equal([Second, Unrelated], GetLinks(host, loaded));

        host.Save(loaded);
        Assert.Equal([Second, Unrelated], GetLinks(host, host.GetItems().OfType<T>().Single()));
    }

    private Task<PersistenceHost> CreateAsync(params string[] files) => CreateAsync(CollectionType.movies, files);

    private async Task<PersistenceHost> CreateAsync(CollectionType? type, params string[] files)
    {
        var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Library", type, string.Join('\n', files)), AddProbe);
        for (var i = 0; i < files.Length; i++)
        {
            host.AddFile(files[i], 1000 + i);
        }

        await host.ScanAsync();
        return host;
    }

    private void AddProbe(IServiceCollection services)
    {
        var encoder = new Mock<IMediaEncoder>();
        encoder.Setup(e => e.GetMediaInfo(It.IsAny<MediaInfoRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync((MediaInfoRequest request, CancellationToken _) =>
        {
            _probes.Enqueue(request.MediaSource.Path);
            if (request.MediaSource.Path == _brokenPath)
            {
                throw new InvalidOperationException("Not a video.");
            }

            return request.MediaSource.Path.EndsWith(".srt", StringComparison.Ordinal)
                ? new MediaInfo { MediaStreams = [new() { Type = MediaStreamType.Subtitle, Codec = "subrip" }] }
                : _media;
        });
        services.AddSingleton(encoder.Object);
        services.AddSingleton<IMetadataProvider, ProbeProvider>();
    }

    /// <summary>
    /// Does what Stage 3 does with the poster that a provider has for a movie.
    /// </summary>
    private sealed class PosterDownloader(IFileSystem fileSystem) : IEnrichmentInterceptor
    {
        public string Name => "Posters";

        public int Order => 0;

        public ValueTask<EnrichedItem> InterceptAsync(EnrichedItem item, ScanContext context, EnrichmentOptions options, CancellationToken cancellationToken)
        {
            if (item.Item is not Movie movie || movie.HasImage(ImageType.Primary))
            {
                return ValueTask.FromResult(item);
            }

            var path = System.IO.Path.Combine(movie.GetInternalMetadataPath(), "poster.jpg");
            ((InMemoryFileSystem)fileSystem).AddFile(path, 10);
            movie.ImageInfos = [new ItemImageInfo { Path = path, Type = ImageType.Primary }];
            return ValueTask.FromResult(item with { Images = movie.ImageInfos, ImagesChanged = true });
        }
    }
}
