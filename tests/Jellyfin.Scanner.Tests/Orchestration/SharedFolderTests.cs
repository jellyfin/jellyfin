using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Scanner.Tests.Baseline;
using Jellyfin.Scanner.Tests.Persistence;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Scanner.Tests.Orchestration;

/// <summary>
/// A second library with a folder of the first one: the same folder, or one inside it. Like the server does, the folder has the
/// type of the first library, whichever of them is scanned.
/// </summary>
[Collection(ServerHostTests.Name)]
public class SharedFolderTests
{
    private const string Film = "Sub/Film (2000)/Film (2000).mkv";
    private const string New = "Sub/New (2001)/New (2001).mkv";

    private static readonly string _views = Path.Combine(FixtureLibrary.MemoryRoot, "config", "root", "default");
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(20);

    private readonly FixtureLibrary _library = new("Movies", CollectionType.movies, Film);
    private readonly FileGate _gate;

    public SharedFolderTests()
    {
        _gate = new FileGate(_library.GetFullPath(New));
    }

    [Theory]
    [InlineData("", CollectionType.movies)]
    [InlineData("Sub", CollectionType.movies)]
    [InlineData("", CollectionType.homevideos)]
    [InlineData("Sub", CollectionType.homevideos)]
    public async Task AddedLibrary_KeepsWhatTheFirstStored(string folder, CollectionType type)
    {
        await using var host = await CreateAsync();
        var stored = host.GetSnapshot();

        await AddSecondAsync(host, folder, type);

        Assert.Equal(stored, host.GetSnapshot());
    }

    [Theory]
    [InlineData("", CollectionType.movies)]
    [InlineData("", CollectionType.homevideos)]
    [InlineData("Sub", CollectionType.homevideos)]
    public async Task FullScanOfTheSecondLibrary_KeepsWhatTheFirstStored(string folder, CollectionType type)
    {
        await using var host = await CreateAsync();
        await AddSecondAsync(host, folder, type);
        host.AddFile(New);
        _gate.Open();
        await AssertCompletedAsync(host, host.Scanner.QueueScan(new ScanRequest { LibraryIds = [GetLibraryId(host, "Movies")] }));
        var stored = host.GetSnapshot();

        await AssertCompletedAsync(host, host.Scanner.QueueScan(new ScanRequest { Mode = ScanMode.Full, LibraryIds = [GetLibraryId(host, "Second")] }));

        Assert.Equal(stored, host.GetSnapshot());
    }

    [Theory]
    [InlineData("", CollectionType.homevideos)]
    [InlineData("Sub", CollectionType.homevideos)]
    public async Task NewFile_FoundByAScanOfAllLibraries_GetsTheTypeOfTheFirst(string folder, CollectionType type)
    {
        await using var host = await CreateAsync();
        await AddSecondAsync(host, folder, type);
        host.AddFile(New);
        _gate.Open();

        await AssertCompletedAsync(host, host.Scanner.QueueScan(new ScanRequest()));

        Assert.IsType<Movie>(Assert.Single(host.GetItems(), i => i.Path == _library.GetFullPath(New)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Sub")]
    public async Task ScansOfEachLibrary_DoNotRunAtTheSameTime(string folder)
    {
        await using var host = await CreateAsync();
        await AddSecondAsync(host, folder, CollectionType.movies);
        host.AddFile(New);
        var second = new ScanRequest { LibraryIds = [GetLibraryId(host, "Second")] };

        var scanned = host.Scanner.QueueScan(new ScanRequest { LibraryIds = [GetLibraryId(host, "Movies")] });
        await _gate.WaitForScanAsync();
        var queued = host.Scanner.QueueScan(second);
        try
        {
            Assert.Null(GetScan(host, second).StartedUtc);
        }
        finally
        {
            _gate.Open();
        }

        await AssertCompletedAsync(host, scanned, queued);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Sub")]
    public async Task NewFile_FoundByScansOfEachLibrary_IsWrittenOnce(string folder)
    {
        await using var host = await CreateAsync();
        await AddSecondAsync(host, folder, CollectionType.movies);
        host.AddFile(New);
        host.Events.Clear();
        var second = new ScanRequest { LibraryIds = [GetLibraryId(host, "Second")] };

        // Unless the second scan waits, both of them find the file before one of them stores it.
        var scanned = host.Scanner.QueueScan(new ScanRequest { LibraryIds = [GetLibraryId(host, "Movies")] });
        await _gate.WaitForScanAsync();
        var queued = host.Scanner.QueueScan(second);
        if (GetScan(host, second).StartedUtc is not null)
        {
            await _gate.WaitForScanAsync();
        }

        _gate.Open();
        await AssertCompletedAsync(host, scanned, queued);

        Assert.Equal(["Added " + New], host.Events.Where(e => e.Contains("New (2001)", StringComparison.Ordinal)));
    }

    private async Task<PersistenceHost> CreateAsync()
    {
        var host = await PersistenceHost.CreateAsync(_library, s => s.AddSingleton<IFileScanInterceptor>(_gate));
        await host.ScanAsync();
        return host;
    }

    // What the server does when a library is added: it stores the library, then scans it.
    private static async Task AddSecondAsync(PersistenceHost host, string folder, CollectionType type)
    {
        host.FileSystem.AddShortcut(Path.Combine(_views, "Second", "Second.mblink"), Path.Combine(host.GetPath(string.Empty), folder));
        host.FileSystem.AddFile(Path.Combine(_views, "Second", type + ".collection"));
        await host.LibraryManager.ValidateTopLibraryFolders(TestContext.Current.CancellationToken);
        await AssertCompletedAsync(host, host.Scanner.QueueScan(new ScanRequest { LibraryIds = [GetLibraryId(host, "Second")] }));
    }

    private static async Task AssertCompletedAsync(PersistenceHost host, params Task<ScanResult>[] scans)
    {
        var results = await Task.WhenAll(scans).WaitAsync(_timeout, TestContext.Current.CancellationToken);
        Assert.True(host.Errors.Count == 0, string.Join(Environment.NewLine, host.Errors));
        Assert.All(results, r => Assert.Equal((ScanStatus.Completed, null), (r.Status, r.Error)));
    }

    private static Guid GetLibraryId(PersistenceHost host, string name)
        => host.LibraryManager.GetUserRootFolder().Children.OfType<CollectionFolder>().Single(f => f.Name == name).Id;

    private static ActiveScan GetScan(PersistenceHost host, ScanRequest request)
        => host.Scanner.GetScans().Single(s => s.Request.CorrelationId.Equals(request.CorrelationId));

    /// <summary>
    /// Holds every scan that finds a file until the test lets them go on.
    /// </summary>
    private sealed class FileGate(string path) : IFileScanInterceptor
    {
        private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Channel<ScanContext> _arrivals = Channel.CreateUnbounded<ScanContext>();

        public string Name => "Gate";

        public int Order => 0;

        public async ValueTask<ScannedFile?> InterceptAsync(ScannedFile file, ScanContext context, CancellationToken cancellationToken)
        {
            if (string.Equals(file.Path, path, StringComparison.Ordinal))
            {
                _arrivals.Writer.TryWrite(context);
                await _open.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            return file;
        }

        public async Task WaitForScanAsync()
            => await _arrivals.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(_timeout, TestContext.Current.CancellationToken);

        public void Open() => _open.TrySetResult();
    }
}
