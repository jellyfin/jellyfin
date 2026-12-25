using System;
using System.IO;
using System.Threading.Tasks;
using Emby.Server.Implementations.IO;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.IO;

public class FileRefresherTests
{
    [Fact]
    public async Task ProcessPathChanges_PathLookupThrows_StillRefreshesRemainingPaths()
    {
        var tempDir = Directory.CreateTempSubdirectory("filerefresher");
        try
        {
            // Ordered so the failing path is dequeued first.
            var failingPath = Path.Combine(tempDir.FullName, "failing", "episode.mkv");
            var workingPath = Directory.CreateDirectory(Path.Combine(tempDir.FullName, "working")).FullName;

            var workingItem = new Folder { Path = workingPath, Name = "working" };
            var workingItemFound = new TaskCompletionSource();

            var libraryManager = new Mock<ILibraryManager>(MockBehavior.Loose);
            libraryManager.Setup(x => x.FindByPath(failingPath, null))
                .Throws(new ObjectDisposedException("IServiceProvider"));
            libraryManager.Setup(x => x.FindByPath(workingPath, null))
                .Returns(workingItem)
                .Callback(() => workingItemFound.TrySetResult());

            using var refresher = new FileRefresher(
                failingPath,
                Options.Create(new ServerConfiguration { LibraryMonitorDelay = 1 }),
                libraryManager.Object,
                NullLogger.Instance);
            refresher.AddPath(workingPath);

            await workingItemFound.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

            libraryManager.Verify(x => x.FindByPath(failingPath, null), Times.Once);
        }
        finally
        {
            tempDir.Delete(true);
        }
    }
}
