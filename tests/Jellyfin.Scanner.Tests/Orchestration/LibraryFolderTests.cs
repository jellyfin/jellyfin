using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Persistence;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Scanner.Tests.Orchestration;

/// <summary>
/// What happens to libraries when their configuration changes. The first one is in every test already.
/// </summary>
[Collection(ServerHostTests.Name)]
public class LibraryFolderTests
{
    private const string Film = "Film (2000)/Film (2000).mkv";

    private static readonly string _views = Path.Combine(FixtureLibrary.MemoryRoot, "config", "root", "default");
    private static readonly string _secondPath = Path.Combine(FixtureLibrary.MemoryRoot, "media", "Second");

    [Fact]
    public async Task NewLibrary_IsAddedWithItsFolder()
    {
        await using var host = await CreateAsync();
        host.FileSystem.AddFile(Path.Combine(_secondPath, "Song.mp3"));
        AddLibrary(host, "Second", _secondPath, "music");

        await UpdateAsync(host);

        var library = GetLibrary(host, "Second");
        var folder = Assert.Single(library.GetPhysicalFolders());
        Assert.Equal((CollectionType.music, _secondPath), (library.CollectionType, folder.Path));
        Assert.Equal(host.LibraryManager.RootFolder.Id, folder.ParentId);
        Assert.Equal([host.GetPath(string.Empty).TrimEnd('/', '\\'), _secondPath], GetRootFolders(host));

        // Nothing is left to do.
        host.Events.Clear();
        host.Plans.Clear();
        await UpdateAsync(host);
        Assert.Empty(host.Events);
        Assert.Empty(host.Plans.Results);
    }

    [Fact]
    public async Task RemovedLibrary_IsDeletedWithEverythingInIt()
    {
        await using var host = await CreateAsync();
        Assert.NotEmpty(host.GetItems());

        host.FileSystem.Remove(Path.Combine(_views, "Movies"));
        await UpdateAsync(host);

        Assert.Empty(host.LibraryManager.GetUserRootFolder().Children);
        Assert.Empty(GetRootFolders(host));
        Assert.Empty(host.GetItems());
    }

    [Fact]
    public async Task UnreachableFolder_KeepsItsItems()
    {
        await using var host = await CreateAsync();
        var count = host.GetItems().Count;

        host.FileSystem.Remove(host.GetPath("Film (2000)"));
        await UpdateAsync(host);

        Assert.Equal(count, host.GetItems().Count);
        Assert.Single(GetLibrary(host, "Movies").GetPhysicalFolders());
    }

    [Fact]
    public async Task UnreadableShortcut_DeletesNothing()
    {
        await using var host = await CreateAsync();
        var shortcut = Path.Combine(_views, "Movies", "Movies.mblink");

        host.FileSystem.AddShortcut(shortcut, string.Empty);
        await UpdateAsync(host);

        Assert.Single(GetRootFolders(host));
        Assert.NotEmpty(host.GetItems());
    }

    [Fact]
    public async Task FolderInAnotherLibrary_IsNotARootFolder()
    {
        await using var host = await CreateAsync();
        AddLibrary(host, "Second", host.GetPath("Film (2000)"), "movies");

        await UpdateAsync(host);

        Assert.NotNull(GetLibrary(host, "Second"));
        Assert.Single(GetRootFolders(host));
    }

    /// <summary>
    /// Every scan updates the libraries when it starts. One that has already listed them must not delete a library that is added
    /// right after that.
    /// </summary>
    /// <returns>A task.</returns>
    [Fact]
    public async Task LibraryAddedDuringAnUpdate_Stays()
    {
        var pause = new PauseBeforeSaving();
        await using var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, Film), s => s.AddSingleton<IPersistenceInterceptor>(pause));
        var adding = Task.CompletedTask;
        pause.Action = async () =>
        {
            host.FileSystem.AddFile(Path.Combine(_secondPath, "Song.mp3"));
            AddLibrary(host, "Second", _secondPath, "music");
            adding = Task.Run(() => UpdateAsync(host));

            // It can wait for the update that is running, so that one must not wait for it.
            await Task.WhenAny(adding, Task.Delay(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken));
        };

        // So that there is something to save after the libraries have been listed.
        host.LibraryManager.RootFolder.PhysicalLocationsList = [];
        await UpdateAsync(host);
        await adding;

        Assert.Null(pause.Action);
        Assert.Single(GetLibrary(host, "Second").GetPhysicalFolders());
        Assert.Equal(2, GetRootFolders(host).Length);
    }

    [Fact]
    public async Task UpdatesAtTheSameTime_AddALibraryOnce()
    {
        await using var host = await CreateAsync();
        for (var i = 0; i < 10; i++)
        {
            var path = Path.Combine(FixtureLibrary.MemoryRoot, "media", "New " + i);
            host.FileSystem.AddFile(Path.Combine(path, Film));
            AddLibrary(host, "New " + i, path, "movies");

            await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Task.Run(() => UpdateAsync(host))));

            Assert.Single(GetLibrary(host, "New " + i).GetPhysicalFolders());
        }

        Assert.Equal(11, GetRootFolders(host).Length);
        Assert.Empty(host.Errors);
    }

    private static async Task<PersistenceHost> CreateAsync()
    {
        var host = await PersistenceHost.CreateAsync(new FixtureLibrary("Movies", CollectionType.movies, Film));
        await host.ScanAsync();
        return host;
    }

    private static Task UpdateAsync(PersistenceHost host) => host.LibraryManager.ValidateTopLibraryFolders(TestContext.Current.CancellationToken);

    private static void AddLibrary(PersistenceHost host, string name, string path, string type)
    {
        host.FileSystem.AddShortcut(Path.Combine(_views, name, name + ".mblink"), path);
        host.FileSystem.AddFile(Path.Combine(_views, name, type + ".collection"));
    }

    private static CollectionFolder GetLibrary(PersistenceHost host, string name)
        => host.LibraryManager.GetUserRootFolder().Children.OfType<CollectionFolder>().Single(f => f.Name == name);

    private static string[] GetRootFolders(PersistenceHost host)
        => [.. host.LibraryManager.RootFolder.Children.Select(c => c.Path).Order(StringComparer.Ordinal)];

    /// <summary>
    /// Does something once, before the first plan is saved.
    /// </summary>
    private sealed class PauseBeforeSaving : IPersistenceInterceptor
    {
        public string Name => "Pause";

        public int Order => 0;

        public Func<Task>? Action { get; set; }

        public async ValueTask<PersistencePlan> BeforeWriteAsync(PersistencePlan plan, CancellationToken cancellationToken)
        {
            if (Action is { } action)
            {
                Action = null;
                await action();
            }

            return plan;
        }
    }
}
