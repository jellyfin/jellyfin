using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Persistence;

/// <summary>
/// Playlists and box sets with a file that names what is in them, which can be anything that the same scan finds.
/// </summary>
/// <remarks>
/// The real providers read these files from the disk, so others stand in for them here.
/// </remarks>
[Collection(ServerHostTests.Name)]
public class ListFileTests
{
    private const string List = "Abba/Best.m3u";
    private const string First = "Abba/Gold/01.mp3";
    private const string Second = "Abba/Gold/02.mp3";

    // The songs are in a folder below the playlist, or next to it.
    [Theory]
    [InlineData(ScanMode.ScanChanged, List)]
    [InlineData(ScanMode.ScanChanged, "Abba/Gold/Gold.m3u")]
    [InlineData(ScanMode.ScanAll, List)]
    [InlineData(ScanMode.ScanAll, "Abba/Gold/Gold.m3u")]
    [InlineData(ScanMode.ScanPaths, List)]
    [InlineData(ScanMode.ScanPaths, "Abba/Gold/Gold.m3u")]
    public async Task NewPlaylistFile_HasTheSongsFoundWithIt(ScanMode mode, string list)
    {
        var file = new PlaylistFile { Songs = [First, Second, First] };
        await using var host = await CreateAsync(file, First, Second, list);

        await host.ScanAsync(new ScanRequest { Mode = mode, RootPaths = mode == ScanMode.ScanPaths ? [host.GetPath("Abba")] : [] });

        AssertEntries(host, list, First, Second, First);

        await host.ScanAsync();
        Assert.Equal(1, file.Reads);
    }

    [Fact]
    public async Task EditedPlaylistFile_HasTheSongFoundWithIt()
    {
        var file = new PlaylistFile { Songs = [First] };
        await using var host = await CreateAsync(file, First);
        await host.ScanAsync();
        host.AddFile(List);
        await host.ScanAsync();
        AssertEntries(host, List, First);

        file.Songs = [First, Second, First];
        host.AddFile(Second);
        host.FileSystem.AddFile(host.GetPath(List), 2048, DateTime.UtcNow);
        await host.ScanAsync();

        AssertEntries(host, List, First, Second, First);
    }

    [Fact]
    public async Task PlaylistFile_HasSongsOfALibraryScannedLater()
    {
        var root = Path.Combine(FixtureLibrary.MemoryRoot, "media", "Second");
        var song = Path.Combine(root, "Song.mp3");
        var view = Path.Combine(FixtureLibrary.MemoryRoot, "config", "root", "default", "Second");
        await using var host = await CreateAsync(new PlaylistFile { Songs = [song] }, First, List);
        host.FileSystem.AddFile(song);
        host.FileSystem.AddShortcut(Path.Combine(view, "Second.mblink"), root);
        host.FileSystem.AddFile(Path.Combine(view, "music.collection"));
        await host.LibraryManager.ValidateTopLibraryFolders(TestContext.Current.CancellationToken);

        var result = await host.Scanner.RunAsync(new ScanRequest(), null, TestContext.Current.CancellationToken);

        Assert.Equal((ScanStatus.Completed, null), (result.Status, result.Error));
        AssertEntries(host, List, song);
    }

    // They come first in the library, and one of the items so late that it is stored in another transaction.
    [Theory]
    [InlineData("A [playlist]", "playlist.xml", CollectionType.music, ".mp3")]
    [InlineData("A [boxset]", "collection.xml", CollectionType.movies, ".mkv")]
    public async Task NewListFolder_HasItemsOfTheWholeLibrary(string list, string file, CollectionType type, string extension)
    {
        var (first, last) = (GetMedia("Brazil"), GetMedia("Yield"));
        await using var host = await CreateAsync(list, type, [$"{list}/{file}", first, last, .. Enumerable.Range(0, 100).Select(i => GetMedia($"Item {i}"))], [first, last]);

        await host.ScanAsync();

        AssertEntries(host, list, first, last);

        string GetMedia(string name) => $"{name}/{name}{extension}";
    }

    // The songs are stored by then, but the list is not read yet.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledScan_LeavesTheListToTheNextOne(bool isKnown)
    {
        var file = new PlaylistFile { Songs = [First] };
        await using var host = await CreateAsync(file, First);
        if (isKnown)
        {
            host.AddFile(List);
            await host.ScanAsync();
        }

        var reads = file.Reads;
        file.Songs = [First, Second, First];
        host.AddFile(Second);
        host.FileSystem.AddFile(host.GetPath(List), 2048, DateTime.UtcNow);
        using var cancellation = new CancellationTokenSource();
        host.Plans.Executed = _ => cancellation.Cancel();
        var result = await host.Scanner.RunAsync(new ScanRequest(), null, cancellation.Token);
        host.Plans.Executed = null;
        Assert.Equal((ScanStatus.Cancelled, reads), (result.Status, file.Reads));

        await host.ScanAsync();

        AssertEntries(host, List, First, Second, First);
    }

    [Fact]
    public async Task ListInTwoLibraries_IsReadOnce()
    {
        const string Song = "Zappa/01.mp3";
        var file = new PlaylistFile { Songs = [Song] };
        await using var host = await CreateAsync(file, List, Song);
        var view = Path.Combine(FixtureLibrary.MemoryRoot, "config", "root", "default", "Second");
        host.FileSystem.AddShortcut(Path.Combine(view, "Second.mblink"), host.GetPath("Abba"));
        host.FileSystem.AddFile(Path.Combine(view, "music.collection"));
        await host.LibraryManager.ValidateTopLibraryFolders(TestContext.Current.CancellationToken);

        var result = await host.Scanner.RunAsync(new ScanRequest(), null, TestContext.Current.CancellationToken);

        Assert.Equal((ScanStatus.Completed, null), (result.Status, result.Error));
        Assert.Equal(1, file.Reads);
        AssertEntries(host, List, Song);
    }

    [Fact]
    public async Task MovedPlaylistFile_KeepsItsIdAndImage()
    {
        const string Moved = "Other/Best.m3u";
        await using var host = await CreateAsync(new PlaylistFile { Songs = [First, Second] }, First, Second);
        host.AddFile(List, 777);
        await host.ScanAsync();
        var list = host.GetItem<Playlist>(List);
        var image = Path.Combine(list.GetInternalMetadataPath(), "poster.png");
        list.ImageInfos = [new ItemImageInfo { Path = image, Type = ImageType.Primary }, new ItemImageInfo { Path = host.GetPath("Abba/Best.jpg"), Type = ImageType.Thumb }];
        host.Save(list);

        host.Move(List, Moved);
        var results = await host.ScanAsync();

        Assert.Equal(list.Id, host.GetItem<Playlist>(Moved).Id);
        AssertEntries(host, Moved, First, Second);

        // Stage 3 looks for the images on the disk, so this is what was stored before.
        var move = Assert.Single(results[0].Plan.Operations, o => o.Kind == PersistenceOperationKind.Move);
        Assert.Equal(image, Assert.Single(move.Item!.ImageInfos).Path);
    }

    [Fact]
    public async Task BoxSetFolder_ListsItsOwnMovieAndOthers()
    {
        const string List = "A [boxset]";
        const string Inside = "A [boxset]/Brazil/Brazil.mkv";
        const string Outside = "Yield/Yield.mkv";
        await using var host = await CreateAsync(List, CollectionType.movies, [$"{List}/collection.xml", Inside, Outside], [Outside, Inside]);

        await host.ScanAsync();

        AssertEntries(host, List, Outside, Inside);
        Assert.Equal(host.GetItem<BoxSet>(List).Id, host.GetItem<Movie>(Inside).ParentId);
    }

    // What a new list has at first would replace what its file says.
    [Theory]
    [InlineData("A [playlist]", "playlist.xml", CollectionType.music, "Brazil/Brazil.mp3")]
    [InlineData("A [boxset]", "collection.xml", CollectionType.movies, "Brazil/Brazil.mkv")]
    public async Task ListFile_IsReadBeforeItIsWritten(string list, string file, CollectionType type, string item)
    {
        var written = new List<int>();
        var saver = new Mock<IMetadataSaver>();
        saver.Setup(s => s.Name).Returns("List file");
        saver.Setup(s => s.IsEnabledFor(It.IsAny<BaseItem>(), It.IsAny<ItemUpdateType>())).Returns((BaseItem i, ItemUpdateType _) => i is Playlist or BoxSet);
        saver.Setup(s => s.SaveAsync(It.IsAny<BaseItem>(), It.IsAny<CancellationToken>()))
            .Callback((BaseItem i, CancellationToken _) => written.Add(((Folder)i).LinkedChildren.Length))
            .Returns(Task.CompletedTask);
        await using var host = await CreateAsync(list, type, [$"{list}/{file}", item], [item], s => s.AddSingleton(saver.Object));

        await host.ScanAsync();

        Assert.Equal([1], written);
    }

    [Fact]
    public async Task Progress_CountsAListOnce()
    {
        await using var host = await CreateAsync(new PlaylistFile { Songs = [First, Second] }, First, Second, List);
        var progress = new ConcurrentQueue<ScanProgress>();
        host.Scanner.ProgressChanged += (_, e) => progress.Enqueue(e.Progress);

        await host.ScanAsync();

        Assert.Equal((100, host.GetItems().Count), (progress.Last().Percent, progress.Last().Enriched));
    }

    private static async Task<PersistenceHost> CreateAsync(PlaylistFile file, params string[] files)
    {
        var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Music", CollectionType.music, string.Join('\n', files)), s => s.AddSingleton<IMetadataProvider>(file));
        file.FindSong = path => host.LibraryManager.FindByPath(host.GetPath(path), false);
        return host;
    }

    private static Task<PersistenceHost> CreateAsync(string list, CollectionType type, string[] files, string[] entries, Action<IServiceCollection>? configure = null)
    {
        var library = new FixtureLibrary("Library", type, string.Join('\n', files));
#pragma warning disable CS0618 // This is all that these files have.
        library.SetMetadata(list, i => ((Folder)i).LinkedChildren = entries.Select(e => new LinkedChild { Path = library.GetFullPath(e) }).ToArray());
#pragma warning restore CS0618
        return PersistenceHost.CreateAsync(library, s =>
        {
            s.AddSingleton<IMetadataProvider>(new InMemoryMetadataProvider<Playlist>(library));
            configure?.Invoke(s);
        });
    }

    private static void AssertEntries(PersistenceHost host, string list, params string[] entries)
    {
        var items = host.GetItems();
        var folder = Assert.IsAssignableFrom<Folder>(Assert.Single(items, i => i.Path == host.GetPath(list)));
        Assert.Equal(entries.Select(host.GetPath), folder.LinkedChildren.Select(l => items.Single(i => i.Id.Equals(l.ItemId!.Value)).Path));
    }

    /// <summary>
    /// Does what the server does for a file such as <c>.m3u</c>: takes the songs that are in the database, and leaves out the others.
    /// </summary>
    private sealed class PlaylistFile : ILocalMetadataProvider<Playlist>, IForcedProvider, IHasItemChangeMonitor
    {
        public string Name => "Playlist file";

        public IReadOnlyList<string> Songs { get; set; } = [];

        public Func<string, BaseItem?>? FindSong { get; set; }

        public int Reads { get; private set; }

        public Task<MetadataResult<Playlist>> GetMetadata(ItemInfo info, IDirectoryService directoryService, CancellationToken cancellationToken)
        {
            Reads++;
            var links = Songs.Select(FindSong!).OfType<BaseItem>().Select(LinkedChild.Create).ToArray();
            return Task.FromResult(new MetadataResult<Playlist> { Item = new Playlist { Path = info.Path, LinkedChildren = links }, HasMetadata = links.Length > 0 });
        }

        public bool HasChanged(BaseItem item, IDirectoryService directoryService)
            => directoryService.GetFile(item.Path) is { } file && item.HasChanged(file.LastWriteTimeUtc);
    }
}
