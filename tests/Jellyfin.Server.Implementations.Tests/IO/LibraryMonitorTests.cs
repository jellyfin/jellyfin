using System;
using System.Collections.Generic;
using System.IO;
using Emby.Server.Implementations.IO;
using Emby.Server.Implementations.Library;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.IO;

public class LibraryMonitorTests
{
    [Fact]
    public void ReportFileSystemChanged_DuringLibraryScan_DefersRefresherUntilScanEnds()
    {
        var tempDir = Directory.CreateTempSubdirectory("librarymonitor");
        try
        {
            var mediaPath = Path.Combine(tempDir.FullName, "episode.mkv");
            File.WriteAllText(mediaPath, "test");

            var fileSystem = new Mock<IFileSystem>();
            fileSystem.Setup(f => f.GetFileSystemInfo(mediaPath)).Returns(new FileSystemMetadata
            {
                FullName = mediaPath,
                Name = "episode.mkv",
                IsDirectory = false,
                Exists = true
            });
            fileSystem.Setup(f => f.AreEqual(It.IsAny<string>(), It.IsAny<string>()))
                .Returns((string first, string second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase));

            var configuration = new Mock<IServerConfigurationManager>();
            configuration.Setup(c => c.Configuration)
                .Returns(new ServerConfiguration { LibraryMonitorDelay = 60 });

            var logger = new RecordingLogger<LibraryMonitor>();
            using var monitor = new LibraryMonitor(
                logger,
                new Mock<ILibraryManager>().Object,
                configuration.Object,
                fileSystem.Object,
                new Mock<IDirectoryService>().Object,
                new Mock<IHostApplicationLifetime>().Object,
                new DotIgnoreIgnoreRule());

            monitor.BeginLibraryScan();
            monitor.ReportFileSystemChanged(mediaPath);

            Assert.DoesNotContain(logger.Messages, message => message.Contains("New file refresher created", StringComparison.Ordinal));

            monitor.EndLibraryScan();

            Assert.Contains(logger.Messages, message => message.Contains("New file refresher created", StringComparison.Ordinal));
        }
        finally
        {
            tempDir.Delete(true);
        }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Messages.Add(formatter(state, exception));
    }
}
