using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AutoFixture;
using AutoFixture.AutoMoq;
using Emby.Naming.Common;
using Emby.Server.Implementations.ScheduledTasks.Tasks;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Serialization;
using MediaBrowser.Model.Tasks;
using Moq;
using Xunit;
using ServerLibraryManager = Emby.Server.Implementations.Library.LibraryManager;

namespace Jellyfin.Server.Implementations.Tests.Library;

[Collection("LibraryManagerTests")]
public class LibraryManagerScanTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StartScanInBackground_QueuesOnlyWhenIdle(bool scanRunning)
    {
        var fixture = new Fixture().Customize(new AutoMoqCustomization());
        fixture.Register(() => new NamingOptions());
        var configuration = fixture.Freeze<Mock<IServerConfigurationManager>>();
        configuration.Setup(c => c.Configuration).Returns(new ServerConfiguration());
        configuration.Setup(c => c.ApplicationPaths.ProgramDataPath).Returns("/data");
        var tasks = fixture.Freeze<Mock<ITaskManager>>();
        var manager = fixture.Create<ServerLibraryManager>();
        typeof(ServerLibraryManager).GetProperty(nameof(ServerLibraryManager.IsScanRunning))!.SetValue(manager, scanRunning);

        await manager.StartScanInBackground().ConfigureAwait(true);

        tasks.Verify(t => t.QueueScheduledTask<RefreshMediaLibraryTask>(), scanRunning ? Times.Never() : Times.Once());
        tasks.Verify(t => t.CancelIfRunningAndQueue<RefreshMediaLibraryTask>(), Times.Never());
    }

    [Fact]
    public async Task ValidateMediaLibrary_RestartsScheduledScan()
    {
        var fixture = new Fixture().Customize(new AutoMoqCustomization());
        fixture.Register(() => new NamingOptions());
        var configuration = fixture.Freeze<Mock<IServerConfigurationManager>>();
        configuration.Setup(c => c.Configuration).Returns(new ServerConfiguration());
        configuration.Setup(c => c.ApplicationPaths.ProgramDataPath).Returns("/data");
        var tasks = fixture.Freeze<Mock<ITaskManager>>();
        var manager = fixture.Create<ServerLibraryManager>();

        await manager.ValidateMediaLibrary(new Progress<double>(), CancellationToken.None).ConfigureAwait(true);

        tasks.Verify(t => t.CancelIfRunningAndQueue<RefreshMediaLibraryTask>(), Times.Once());
        tasks.Verify(t => t.QueueScheduledTask<RefreshMediaLibraryTask>(), Times.Never());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddVirtualFolder_ReconciliationFails_StartsTheLibraryMonitorAgain(bool refreshLibrary)
    {
        // Saving the library options goes through these process-wide statics.
        var previousXmlSerializer = CollectionFolder.XmlSerializer;
        var previousApplicationHost = CollectionFolder.ApplicationHost;
        CollectionFolder.XmlSerializer = Mock.Of<IXmlSerializer>();
        CollectionFolder.ApplicationHost = Mock.Of<IServerApplicationHost>();
        var root = Directory.CreateTempSubdirectory("jellyfin-add-folder-");
        try
        {
            var fixture = new Fixture().Customize(new AutoMoqCustomization());
            fixture.Register(() => new NamingOptions());
            var configuration = fixture.Freeze<Mock<IServerConfigurationManager>>();
            configuration.Setup(c => c.Configuration).Returns(new ServerConfiguration());
            configuration.Setup(c => c.ApplicationPaths.ProgramDataPath).Returns("/data");
            configuration.Setup(c => c.ApplicationPaths.DefaultUserViewsPath).Returns(root.FullName);
            fixture.Freeze<Mock<IFileSystem>>().Setup(f => f.GetValidFilename(It.IsAny<string>())).Returns<string>(name => name);
            var monitor = new Mock<ILibraryMonitor>();
            fixture.Inject(new Lazy<ILibraryMonitor>(() => monitor.Object));

            // Nothing here can resolve a root folder, so validating the library folders throws.
            var manager = fixture.Create<ServerLibraryManager>();
            await manager.AddVirtualFolder("Movies", null, new LibraryOptions(), refreshLibrary);

            monitor.Verify(m => m.Stop(), Times.Once());
            monitor.Verify(m => m.Start(), Times.Once());
        }
        finally
        {
            root.Delete(true);
            CollectionFolder.XmlSerializer = previousXmlSerializer;
            CollectionFolder.ApplicationHost = previousApplicationHost;
        }
    }
}
