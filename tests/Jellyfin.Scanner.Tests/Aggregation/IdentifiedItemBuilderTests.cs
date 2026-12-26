using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Aggregation;
using Jellyfin.Scanner.Tests.Identification;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Scanner.Tests.Aggregation;

public class IdentifiedItemBuilderTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Extras_GetOwnerWhicheverComesFirst(bool reverse)
    {
        using var host = new IdentificationHost(
            CollectionType.tvshows,
            "Show/theme.mp3",
            "Show/Season 1/Show S01E01.mkv",
            "Show/extras/Making Of.mkv",
            "Show/trailer.mkv",
            "Empty/theme.mp3");

        var items = await host.BuildAsync(results => reverse ? results.Reverse() : results);

        var series = Assert.Single(host.Context.Scope.GetContainers().Select(c => c.Item).OfType<Series>());
        var extras = items.Where(i => i.Item.ExtraType is not null).ToDictionary(i => host.GetRelativePath(i.Item.Path));
        Assert.Equal((typeof(Audio), series.Id), (extras["Show/theme.mp3"].Item.GetType(), extras["Show/theme.mp3"].Item.OwnerId));
        Assert.Equal((typeof(Video), series.Id), (extras["Show/extras/Making Of.mkv"].Item.GetType(), extras["Show/extras/Making Of.mkv"].Item.OwnerId));
        Assert.Equal((typeof(Trailer), series.Id), (extras["Show/trailer.mkv"].Item.GetType(), extras["Show/trailer.mkv"].Item.OwnerId));
        Assert.Equal("NameExtraTrailer", extras["Show/trailer.mkv"].Item.Name);
        Assert.Equal(Guid.Empty, extras["Empty/theme.mp3"].Item.OwnerId);
        Assert.All(extras.Values, e => Assert.Equal(Guid.Empty, e.Item.ParentId));
        Assert.All(extras.Values, e => Assert.Empty(e.Containers));
    }

    [Fact]
    public async Task KnownFile_KeepsItsId()
    {
        var id = Guid.NewGuid();
        using var host = new IdentificationHost(CollectionType.movies, "Up/Up.mkv", "Up/trailer.mkv");

        var items = await host.BuildAsync(results => results.Select(r => r.File.Path.EndsWith("Up.mkv", StringComparison.Ordinal)
            ? r with { File = r.File with { KnownItemId = id, ChangeKind = FileChangeKind.Unchanged } }
            : r));

        Assert.Equal((id, id), (items[0].Item.Id, items[0].ExistingItemId));
        Assert.Equal(id, items[1].Item.OwnerId);
        Assert.Null(items[1].ExistingItemId);
    }

    [Fact]
    public async Task FilesThatAreNoItems_AreLeftOut()
    {
        using var host = new IdentificationHost(CollectionType.movies, "Up/Up cd1.avi", "Up/Up cd2.avi");

        var item = Assert.Single(await host.BuildAsync());

        Assert.Equal([host.GetFullPath("Up/Up cd2.avi")], Assert.IsType<Movie>(item.Item).AdditionalParts);
        Assert.Empty(await host.BuildAsync(results => results.Take(1).Select(r => r with { Candidates = [new IdentificationCandidate { Kind = MediaKind.Unknown }] })));
    }

    [Fact]
    public async Task CacheOfTheScan_KeepsContainersButNoFiles()
    {
        using var host = new IdentificationHost(
            CollectionType.tvshows,
            Enumerable.Range(1, 50).Select(i => $"Show/Season 1/Show S01E{i:00}.mkv").Append("Show/Season 1/Show S01E01-trailer.mkv"));

        var files = await BuildAsync();
        host.GetService<ExtraOwners>().Release(host.Context.Scope, host.Context.Root.LibraryId);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.Equal(102, files.Count);
        Assert.Equal(0, files.Count(f => f.IsAlive));
        Assert.Equal(2, host.Context.Scope.GetContainers().Count);

        // On its own, so that nothing here refers to the items any more.
        [MethodImpl(MethodImplOptions.NoInlining)]
        async Task<List<WeakReference>> BuildAsync()
            => (await host.BuildAsync()).SelectMany(i => new object[] { i.Item, i.Identification! }).Select(o => new WeakReference(o)).ToList();
    }

    [Fact]
    public async Task AmbiguousFile_IsBuiltForBestCandidate()
    {
        using var host = new IdentificationHost(null, "Show/Show S01E01.mkv", "Show/Show S01E02.mkv");

        var item = (await host.BuildAsync())[0];

        Assert.True(item.Identification!.IsAmbiguous);
        Assert.Equal(MediaKind.Episode, item.Candidate!.Kind);
        Assert.IsType<Episode>(item.Item);
        Assert.DoesNotContain(host.Context.Scope.GetContainers(), c => c.Key.Kind == ContainerKind.Folder);
    }

    [Fact]
    public async Task NewEpisode_UpdatesDateOfSeries()
    {
        using var host = new IdentificationHost(CollectionType.tvshows, "New/New S01E01.mkv", "Old/Old S01E01.mkv");
        var date = new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        host.AddExisting<Series>("New", "New", s => s.DateLastMediaAdded = date);
        host.AddExisting<Series>("Old", "Old", s => s.DateLastMediaAdded = date);

        var items = await host.BuildAsync(results => results.Select(r => r.File.Path.Contains("Old", StringComparison.Ordinal)
            ? r with { File = r.File with { KnownItemId = Guid.NewGuid() } }
            : r));

        Assert.Equal(items[0].Item.DateCreated, Assert.IsType<Series>(items[0].Containers[0].Item).DateLastMediaAdded);
        Assert.Equal(date, Assert.IsType<Series>(items[1].Containers[0].Item).DateLastMediaAdded);
        Assert.Null(Assert.IsType<Season>(items[0].Containers[1].Item).DateLastMediaAdded);
    }

    [Fact]
    public async Task KnownEpisode_DoesNotSetDateOfSeries()
    {
        using var host = new IdentificationHost(CollectionType.tvshows, "Show/Show S01E01.mkv");

        var items = await host.BuildAsync(results => results.Select(r => r with { File = r.File with { KnownItemId = Guid.NewGuid() } }));

        Assert.Null(Assert.IsType<Series>(Assert.Single(items).Containers[0].Item).DateLastMediaAdded);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DateCreated_FollowsConfiguration(bool useFileCreationTime)
    {
        var start = DateTime.UtcNow;
        using var host = new IdentificationHost(CollectionType.movies, "Up/Up.mkv");
        host.MetadataConfiguration.UseFileCreationTimeForDateAdded = useFileCreationTime;

        var item = Assert.Single(await host.BuildAsync()).Item;

        Assert.Equal(useFileCreationTime, item.DateCreated == host.FileSystem.GetFileInfo(item.Path).CreationTimeUtc);
        Assert.Equal(!useFileCreationTime, item.DateCreated >= start);
    }

    // The file system of the server does not report dates for folders.
    [Fact]
    public async Task NewContainer_DoesNotAskForTheDateOfItsFolder()
    {
        var start = DateTime.UtcNow;
        using var host = new IdentificationHost(CollectionType.tvshows, "Show/Show S01E01.mkv");
        var checks = new ConcurrentQueue<string>();
        host.FileSystem.Checking = checks.Enqueue;

        var item = Assert.Single(await host.BuildAsync());

        Assert.DoesNotContain(host.GetFullPath("Show"), checks);
        Assert.Equal(default, item.Containers[0].Item.DateModified);
        Assert.InRange(item.Containers[0].Item.DateCreated, start.AddSeconds(-2), DateTime.UtcNow.AddSeconds(2));
    }

    [Fact]
    public async Task ItemsInTheRoot_HaveTheKnownRootFolderAsParent()
    {
        using var host = new IdentificationHost(CollectionType.tvshows, "Show/Show S01E01.mkv");
        var root = host.AddExisting<Folder>(string.Empty, "Library");

        var item = Assert.Single(await host.BuildAsync());

        Assert.Equal(root.Id, item.Containers[0].Item.ParentId);
    }

    [Fact]
    public async Task InvalidProviderId_IsIgnored()
    {
        using var host = new IdentificationHost(CollectionType.movies, "Up [tmdbid=unknown] [tvdbid=7].mkv");

        var item = Assert.Single(await host.BuildAsync()).Item;

        Assert.Equal("7", Assert.Single(item.ProviderIds).Value);
    }

    [Fact]
    public async Task LockMarker_AppliesToEverythingBelow()
    {
        using var host = new IdentificationHost(CollectionType.tvshows, "Show [dontfetchmeta]/Season 1/01.mkv", "Other/Season 1/01.mkv");

        var items = await host.BuildAsync();

        Assert.Equal([false, false, false], [items[0].Item.IsLocked, .. items[0].Containers.Select(c => c.Item.IsLocked)]);
        Assert.Equal([true, true, true], [items[1].Item.IsLocked, .. items[1].Containers.Select(c => c.Item.IsLocked)]);
    }

    [Fact]
    public async Task LockOfExistingSeries_AppliesToEverythingBelow()
    {
        using var host = new IdentificationHost(CollectionType.tvshows, "Show/Season 1/01.mkv");
        host.AddExisting<Series>("Show", "Show", s => s.IsLocked = true);

        var item = Assert.Single(await host.BuildAsync());

        Assert.Equal([true, true, true], [item.Item.IsLocked, .. item.Containers.Select(c => c.Item.IsLocked)]);
    }

    [Theory]
    [InlineData(CollectionType.movies, "Up/Up.mkv", false)]
    [InlineData(CollectionType.movies, "Up.mkv", true)]
    [InlineData(CollectionType.movies, "Up/VIDEO_TS/VTS_01_1.VOB", false)]
    [InlineData(CollectionType.tvshows, "Show/Season 1/Show S01E01.mkv", true)]
    [InlineData(CollectionType.music, "Album/01.mp3", true)]
    [InlineData(CollectionType.books, "Emma/Emma.epub", false)]
    [InlineData(CollectionType.homevideos, "Trip/1.jpg", false)]
    public async Task IsInMixedFolder_DependsOnWhatTheFolderIs(CollectionType collectionType, string file, bool expected)
    {
        using var host = new IdentificationHost(collectionType, file);

        Assert.Equal(expected, Assert.Single(await host.BuildAsync()).Item.IsInMixedFolder);
    }

    [Fact]
    public async Task IsInMixedFolder_OfExtras()
    {
        using var host = new IdentificationHost(
            CollectionType.movies,
            "Up/Up.mkv",
            "Up/Up-trailer.mkv",
            "Up/extras/A.mkv",
            "Up/extras/B.mkv",
            "Up/interviews/C.mkv");

        var items = await host.BuildAsync();

        Assert.Equal(["A.mkv", "B.mkv"], items.Where(i => i.Item.IsInMixedFolder).Select(i => i.Item.Path[^5..]));
    }

    // Without the word in the path, only the image itself tells. It is opened for each version and part, and only then.
    [Theory]
    [InlineData(IsoType.BluRay)]
    [InlineData(IsoType.Dvd)]
    [InlineData(null)]
    public async Task IsoType_IsReadFromTheImage(IsoType? type)
    {
        var opened = new List<string>();
        using var host = new IdentificationHost(CollectionType.movies, "Up (2009)/Up (2009).iso", "Up (2009)/Up (2009) - Extended.img", "Up (2009)/Up (2009) - Old.dvd.iso", "Up (2009)/Up (2009) - Web.mkv");
        host.ReadImage = path =>
        {
            opened.Add(path);
            return type;
        };

        var video = Assert.Single(await host.BuildAsync());

        var files = video.Candidate!.Info.OtherFiles.ToDictionary(f => System.IO.Path.GetFileName(f.Path), f => (f.VideoType, f.IsoType));
        files[System.IO.Path.GetFileName(video.Item.Path)] = (((Video)video.Item).VideoType, ((Video)video.Item).IsoType);
        Assert.Equal((VideoType.Iso, type), files["Up (2009).iso"]);
        Assert.Equal((VideoType.Iso, type), files["Up (2009) - Extended.img"]);
        Assert.Equal((VideoType.Iso, IsoType.Dvd), files["Up (2009) - Old.dvd.iso"]);
        Assert.Equal((VideoType.VideoFile, null), files["Up (2009) - Web.mkv"]);
        Assert.Equal(["Up (2009) - Extended.img", "Up (2009).iso"], opened.Select(System.IO.Path.GetFileName).Distinct().Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task BrokenImage_IsStillAVideo()
    {
        using var host = new IdentificationHost(CollectionType.movies, "Up.iso");
        host.ReadImage = _ => throw new System.IO.InvalidDataException("Not a disc.");

        var video = Assert.IsType<Movie>(Assert.Single(await host.BuildAsync()).Item);

        Assert.Equal((VideoType.Iso, null), (video.VideoType, video.IsoType));
    }

    [Theory]
    [InlineData("Up.iso", VideoType.Iso, null)]
    [InlineData("Up.dvd.iso", VideoType.Iso, IsoType.Dvd)]
    [InlineData("Up.bluray.img", VideoType.Iso, IsoType.BluRay)]
    [InlineData("Up.bluray.disc", VideoType.BluRay, null)]
    [InlineData("Up.dvd.disc", VideoType.Dvd, null)]
    [InlineData("Unlabelled Shelf Copy (2020).disc", VideoType.VideoFile, null)]
    [InlineData("Up.strm", VideoType.VideoFile, null)]
    public async Task VideoType_ComesFromName(string file, VideoType videoType, IsoType? isoType)
    {
        using var host = new IdentificationHost(CollectionType.movies, file);

        var video = Assert.IsType<Movie>(Assert.Single(await host.BuildAsync()).Item);

        Assert.Equal((videoType, isoType), (video.VideoType, video.IsoType));
        Assert.Equal(file.EndsWith(".disc", StringComparison.Ordinal), video.IsPlaceHolder);
        Assert.Equal(file.EndsWith(".strm", StringComparison.Ordinal), video.IsShortcut);
    }

    [Theory]
    [InlineData("Up/VIDEO_TS/VTS_01_1.VOB", VideoType.Dvd)]
    [InlineData("Up/VIDEO_TS.IFO", VideoType.Dvd)]
    [InlineData("Up/BDMV/index.bdmv", VideoType.BluRay)]
    public async Task VideoType_ComesFromTheContentOfTheFolder(string file, VideoType videoType)
    {
        using var host = new IdentificationHost(CollectionType.movies, file);

        var item = Assert.Single(await host.BuildAsync());

        Assert.Equal((host.GetFullPath("Up"), videoType, (IsoType?)null), (item.Item.Path, ((Movie)item.Item).VideoType, ((Movie)item.Item).IsoType));
    }

    [Fact]
    public async Task MusicAndPlaylists_TakeTagsAndType()
    {
        using var host = new IdentificationHost(CollectionType.music, "Gold/01.mp3", "Gold/Best.m3u", "Party [playlist]/playlist.xml")
            .WithTags("Gold/01.mp3", ("TIT2", "Waterloo"), ("TPE1", "Abba"), ("TPE2", "Various"), ("TALB", "Gold"), ("TRCK", "4"));

        var items = await host.BuildAsync();

        var song = Assert.IsType<Audio>(items[0].Item);
        Assert.Equal(("Waterloo", "Gold", 4, "Abba", "Various"), (song.Name, song.Album, song.IndexNumber, song.Artists[0], song.AlbumArtists[0]));
        var file = Assert.IsType<Playlist>(items[1].Item);
        Assert.Equal((true, MediaType.Audio), (file.OpenAccess, file.PlaylistMediaType));
        Assert.Equal(("Party", MediaType.Unknown), (items[2].Item.Name, Assert.IsType<Playlist>(items[2].Item).PlaylistMediaType));
    }

    [Fact]
    public async Task BuildContainer_HasParentsOutermostFirst()
    {
        using var host = new IdentificationHost(CollectionType.music, "Artist/Album/CD1/01.mp3");
        var item = Assert.Single(await host.BuildAsync());

        var container = IdentifiedItemBuilder.BuildContainer(item.Containers[2], host.Context.Scope);

        Assert.True(container.IsContainer);
        Assert.Same(item.Containers[2].Item, container.Item);
        Assert.Equal(["Artist", "Album"], container.Containers.Select(c => c.Item.Name));
        Assert.Null(container.ExistingItemId);
    }
}
