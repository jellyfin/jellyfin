using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Emby.Server.Implementations.Playlists;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Persistence;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Orchestration;

/// <summary>
/// The folder in which the server keeps the playlists of its users. It is a library of its own that nobody has to add.
/// </summary>
[Collection(ServerHostTests.Name)]
public class PlaylistsFolderTests
{
    private const string Song = "Abba/Gold/01.mp3";

    private static readonly string _path = Path.Combine(FixtureLibrary.MemoryRoot, "config", "data", "playlists");

    [Theory]
    [InlineData(ScanMode.ScanChanged, true)]
    [InlineData(ScanMode.ScanChanged, false)]
    [InlineData(ScanMode.ScanAll, true)]
    [InlineData(ScanMode.ScanAll, false)]
    public async Task PlaylistOfAUser_StaysAsItIs(ScanMode mode, bool hasFile)
    {
        await using var host = await CreateAsync();
        var list = AddPlaylist(host, "Mine", hasFile);

        await ScanAsync(host, mode);
        await ScanAsync(host, mode);

        var stored = Assert.Single(host.GetItems().OfType<Playlist>());
        Assert.Equal((list.Id, "Mine", list.OwnerUserId, false, MediaType.Audio), (stored.Id, stored.Name, stored.OwnerUserId, stored.OpenAccess, stored.PlaylistMediaType));
        Assert.Equal(list.Shares.Single().UserId, Assert.Single(stored.Shares).UserId);
        Assert.Equal([host.GetItem<Audio>(Song).Id], stored.LinkedChildren.Select(l => l.ItemId!.Value));
        Assert.Equal(GetFolder(host).Id, stored.ParentId);
        var result = await host.Scanner.QueueScan(new ScanRequest());
        Assert.Equal((0, 0, 0, 0), (result.ItemsAdded, result.ItemsUpdated, result.ItemsMoved, result.ItemsRemoved));
    }

    // For example from a backup. What is in it is up to the database, like for the collections of the server.
    [Theory]
    [InlineData("New list")]
    [InlineData("New-trailer")]
    [InlineData("New [boxset]")]
    [InlineData("Season 1")]
    [InlineData("subs")]
    [InlineData(".hidden")]
    [InlineData("VIDEO_TS")]
    [InlineData("Best of 2020.mp3")]
    public async Task NewFolder_IsAPlaylist(string name)
    {
        await using var host = await CreateAsync(name);
        host.FileSystem.AddFile(Path.Combine(_path, name, "playlist.xml"));

        await ScanAsync(host);

        var list = Assert.Single(host.GetItems().OfType<Playlist>());
        Assert.Equal((name, Path.Combine(_path, name), GetFolder(host).Id), (list.Name, list.Path, list.ParentId));
        Assert.Equal((MediaType.Video, "From the file"), (list.PlaylistMediaType, list.Overview));
        Assert.Equal([list.Id], host.LibraryManager.GetItemIds(new InternalItemsQuery { AncestorIds = [GetFolder(host).Id] }));
        Assert.Equal([list.Id], GetFolder(host).Children.Select(c => c.Id));
    }

    [Fact]
    public async Task DeletedFolder_RemovesThePlaylist()
    {
        await using var host = await CreateAsync();
        var (gone, left) = (AddPlaylist(host, "Gone", true), AddPlaylist(host, "Left", true));

        host.FileSystem.Remove(gone.Path);
        await ScanAsync(host);

        Assert.Equal([left.Id], host.GetItems().OfType<Playlist>().Select(l => l.Id));
    }

    // Only the database knows what is in the playlists. It can have been restored without the folder, which the server then creates anew.
    [Theory]
    [InlineData(ScanMode.ScanChanged)]
    [InlineData(ScanMode.ScanAll)]
    public async Task EmptyPlaylistsFolder_KeepsThePlaylists(ScanMode mode)
    {
        await using var host = await CreateAsync();
        Playlist[] lists = [AddPlaylist(host, "One", true), AddPlaylist(host, "Two", true)];

        Array.ForEach(lists, l => host.FileSystem.Remove(l.Path));
        await ScanAsync(host, mode);

        Assert.Equal(lists.Select(l => l.Id).Order(), host.GetItems().OfType<Playlist>().Select(l => l.Id).Order());
        Assert.All(host.GetItems().OfType<Playlist>(), l => Assert.Single(l.LinkedChildren));
    }

    [Fact]
    public async Task MissingPlaylistsFolder_KeepsThePlaylists()
    {
        await using var host = await CreateAsync();
        AddPlaylist(host, "Mine", true);

        host.FileSystem.Remove(_path);
        await host.Scanner.QueueScan(new ScanRequest());

        Assert.Contains("Unable to read " + _path, Assert.Single(host.Errors), StringComparison.Ordinal);
        Assert.Single(host.GetItems().OfType<Playlist>());
    }

    [Theory]
    [InlineData(ScanMode.ScanChanged)]
    [InlineData(ScanMode.ScanPaths)]
    public async Task EditedFile_UpdatesThePlaylist_ButNotItsOwnerOrContent(ScanMode mode)
    {
        PlaylistUserPermissions[] shares = [new(Guid.NewGuid())];
        await using var host = await CreateAsync("Mine", shares);
        var list = AddPlaylist(host, "Mine", true);
        await ScanAsync(host);

        var file = Path.Combine(list.Path, "playlist.xml");
        host.FileSystem.AddFile(file, 2048, DateTime.UtcNow.AddMinutes(1));
        await host.Scanner.QueueScan(new ScanRequest { Mode = mode, RootPaths = mode == ScanMode.ScanPaths ? [file] : [] });

        var stored = Assert.Single(host.GetItems().OfType<Playlist>());
        Assert.Equal((list.Id, "From the file", list.OwnerUserId, false), (stored.Id, stored.Overview, stored.OwnerUserId, stored.OpenAccess));
        Assert.Equal([host.GetItem<Audio>(Song).Id], stored.LinkedChildren.Select(l => l.ItemId!.Value));
        Assert.Equal(shares[0].UserId, Assert.Single(stored.Shares).UserId);
    }

    [Fact]
    public async Task DeletedFolder_InATargetedScan_RemovesOnlyThisPlaylist()
    {
        await using var host = await CreateAsync();
        var (gone, left) = (AddPlaylist(host, "Gone", true), AddPlaylist(host, "Left", true));

        host.FileSystem.Remove(gone.Path);
        await host.Scanner.QueueScan(new ScanRequest { Mode = ScanMode.ScanPaths, RootPaths = [gone.Path] });

        Assert.Equal([left.Id], host.GetItems().OfType<Playlist>().Select(l => l.Id));
    }

    // Only the folders are playlists.
    [Fact]
    public async Task OtherFiles_AreNoItems()
    {
        await using var host = await CreateAsync();
        AddPlaylist(host, "Mine", true);
        var before = host.GetItems().Select(i => i.Id).ToHashSet();
        host.FileSystem.AddFile(Path.Combine(_path, "loose.mp3"));
        host.FileSystem.AddFile(Path.Combine(_path, "loose.m3u"));
        host.FileSystem.AddFile(Path.Combine(_path, "Mine", "copy.mp3"));
        host.FileSystem.AddFile(Path.Combine(_path, "Mine", "Folder", "copy.mkv"));

        await ScanAsync(host);

        Assert.Empty(host.GetItems().Where(i => i.Path?.StartsWith(_path, StringComparison.Ordinal) == true && !before.Contains(i.Id)).Select(i => i.Path));
        Assert.Single(host.GetItems().OfType<Playlist>());
    }

    [Fact]
    public async Task ScanOfOneLibrary_LeavesThePlaylistsOut()
    {
        await using var host = await CreateAsync("New");
        host.FileSystem.AddFile(Path.Combine(_path, "New", "playlist.xml"));

        await host.Scanner.QueueScan(new ScanRequest { LibraryIds = [host.LibraryId] });
        Assert.Empty(host.GetItems().OfType<Playlist>());

        await host.Scanner.QueueScan(new ScanRequest { Mode = ScanMode.ScanPaths, RootPaths = [Path.Combine(_path, "New")] });
        Assert.Single(host.GetItems().OfType<Playlist>());
    }

    [Fact]
    public async Task PlaylistsFolderAsALibrary_IsScannedOnce()
    {
        await using var host = await CreateAsync();
        var list = AddPlaylist(host, "Mine [playlist]", true);
        var view = Path.Combine(FixtureLibrary.MemoryRoot, "config", "root", "default", "Second");
        host.FileSystem.AddShortcut(Path.Combine(view, "Second.mblink"), _path);
        await host.LibraryManager.ValidateTopLibraryFolders(TestContext.Current.CancellationToken);

        await ScanAsync(host);

        Assert.Contains(list.Id, host.GetItems().OfType<Playlist>().Select(l => l.Id));
        Assert.Equal(list.OwnerUserId, host.GetItems().OfType<Playlist>().Single(l => l.Id.Equals(list.Id)).OwnerUserId);
    }

    private static PlaylistsFolder GetFolder(PersistenceHost host) => host.LibraryManager.RootFolder.Children.OfType<PlaylistsFolder>().Single();

    // What the playlist manager does if a user makes one.
    private static Playlist AddPlaylist(PersistenceHost host, string name, bool hasFile)
    {
        var path = Path.Combine(_path, name);
        host.FileSystem.AddDirectory(path);
        if (hasFile)
        {
            host.FileSystem.AddFile(Path.Combine(path, "playlist.xml"));
        }

        var list = new Playlist
        {
            Name = name,
            Path = path,
            OwnerUserId = Guid.NewGuid(),
            Shares = [new PlaylistUserPermissions(Guid.NewGuid())],
            PlaylistMediaType = MediaType.Audio,
            LinkedChildren = [LinkedChild.Create(host.GetItem<Audio>(Song))]
        };
        GetFolder(host).AddChild(list);
        return list;
    }

    private static async Task ScanAsync(PersistenceHost host, ScanMode mode = ScanMode.ScanChanged)
    {
        var result = await host.Scanner.QueueScan(new ScanRequest { Mode = mode }).WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        Assert.True(host.Errors.Count == 0, string.Join(Environment.NewLine, host.Errors));
        Assert.Equal((ScanStatus.Completed, null), (result.Status, result.Error));
    }

    private static async Task<PersistenceHost> CreateAsync(string? list = null, PlaylistUserPermissions[]? shares = null)
    {
        var library = new FixtureLibrary("Music", CollectionType.music, Song);
        if (list is not null)
        {
            library.SetMetadata(Path.Combine(_path, list), i =>
            {
                var item = (Playlist)i;
                item.PlaylistMediaType = MediaType.Video;
                item.Overview = "From the file";
                item.Shares = shares ?? [];
            });
        }

        var host = await PersistenceHost.CreateAsync(library, s => s.AddSingleton<IMetadataProvider>(new InMemoryMetadataProvider<Playlist>(library)));
        await host.ScanAsync();

        Mock.Get(host.GetService<IServerApplicationPaths>()).Setup(p => p.DataPath).Returns(Path.GetDirectoryName(_path)!);

        // What the library manager does when it creates the root folder.
        host.FileSystem.AddDirectory(_path);
        var root = host.LibraryManager.RootFolder;
        var folder = new PlaylistsFolder { Id = host.LibraryManager.GetNewItemId(_path, typeof(PlaylistsFolder)), Path = _path, ParentId = root.Id };
        host.LibraryManager.CreateItem(folder, root);
        root.Children = null;
        return host;
    }
}
