using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Persistence;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Scanning.Model;
using Xunit;

namespace Jellyfin.Scanner.Tests.Orchestration;

/// <summary>
/// A second library with a folder of the first one: the same folder, or one inside it. Like on the rest of the server, the folder
/// has the type of the first library that has its top folder, whichever of them is scanned.
/// </summary>
[Collection(ServerHostTests.Name)]
public class SharedFolderTests
{
    private const string Film = "Sub/Film (2000)/Film (2000).mkv";
    private const string New = "Sub/New (2001)/New (2001).mkv";

    private static readonly string _views = Path.Combine(FixtureLibrary.MemoryRoot, "config", "root", "default");
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(20);

    [Theory]
    [InlineData(CollectionType.movies, "", CollectionType.movies)]
    [InlineData(CollectionType.movies, "Sub", CollectionType.movies)]
    [InlineData(CollectionType.movies, "", CollectionType.homevideos)]
    [InlineData(CollectionType.movies, "Sub", CollectionType.homevideos)]
    [InlineData(null, "Sub", CollectionType.homevideos)]
    public async Task AddedLibrary_KeepsWhatTheFirstStored(CollectionType? first, string folder, CollectionType second)
    {
        await using var host = await CreateAsync(first);
        var stored = host.GetSnapshot();

        await AddSecondAsync(host, folder, second);

        Assert.Equal(stored, host.GetSnapshot());
    }

    [Theory]
    [InlineData("", CollectionType.movies)]
    [InlineData("", CollectionType.homevideos)]
    [InlineData("Sub", CollectionType.homevideos)]
    public async Task FullScanOfTheSecondLibrary_KeepsWhatTheFirstStored(string folder, CollectionType type)
    {
        await using var host = await CreateAsync(CollectionType.movies);
        await AddSecondAsync(host, folder, type);
        host.AddFile(New);
        await ScanAsync(host, new ScanRequest { LibraryIds = [GetLibraryId(host, "First")] });
        var stored = host.GetSnapshot();

        await ScanAsync(host, new ScanRequest { Mode = ScanMode.Full, LibraryIds = [GetLibraryId(host, "Second")] });

        Assert.Equal(stored, host.GetSnapshot());
    }

    [Theory]
    [InlineData("", CollectionType.homevideos)]
    [InlineData("Sub", CollectionType.homevideos)]
    public async Task NewFile_FoundByAScanOfAllLibraries_GetsTheTypeOfTheFirst(string folder, CollectionType type)
    {
        await using var host = await CreateAsync(CollectionType.movies);
        await AddSecondAsync(host, folder, type);
        host.AddFile(New);

        await ScanAsync(host, new ScanRequest());

        Assert.IsType<Movie>(Assert.Single(host.GetItems(), i => i.Path == host.GetPath(New)));
    }

    private static async Task<PersistenceHost> CreateAsync(CollectionType? type)
    {
        var host = await PersistenceHost.CreateAsync(new FixtureLibrary("First", type, Film));
        await host.ScanAsync();
        return host;
    }

    // What the server does when a library is added: it stores the library, then scans it.
    private static async Task AddSecondAsync(PersistenceHost host, string folder, CollectionType type)
    {
        host.FileSystem.AddShortcut(Path.Combine(_views, "Second", "Second.mblink"), Path.Combine(host.GetPath(string.Empty), folder));
        host.FileSystem.AddFile(Path.Combine(_views, "Second", type + ".collection"));
        await host.LibraryManager.ValidateTopLibraryFolders(TestContext.Current.CancellationToken);
        await ScanAsync(host, new ScanRequest { LibraryIds = [GetLibraryId(host, "Second")] });
    }

    private static async Task ScanAsync(PersistenceHost host, ScanRequest request)
    {
        var result = await host.Scanner.QueueScan(request).WaitAsync(_timeout, TestContext.Current.CancellationToken);
        Assert.True(host.Errors.Count == 0, string.Join(Environment.NewLine, host.Errors));
        Assert.Equal((ScanStatus.Completed, null), (result.Status, result.Error));
    }

    private static Guid GetLibraryId(PersistenceHost host, string name)
        => host.LibraryManager.GetUserRootFolder().Children.OfType<CollectionFolder>().Single(f => f.Name == name).Id;
}
