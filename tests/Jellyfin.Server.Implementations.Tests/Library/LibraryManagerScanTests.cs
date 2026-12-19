using System;
using System.Threading;
using System.Threading.Tasks;
using AutoFixture;
using AutoFixture.AutoMoq;
using Emby.Naming.Common;
using Emby.Server.Implementations.ScheduledTasks.Tasks;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Tasks;
using Moq;
using Xunit;
using ServerLibraryManager = Emby.Server.Implementations.Library.LibraryManager;

namespace Jellyfin.Server.Implementations.Tests.Library;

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
    [InlineData(ScanStatus.Completed, null)]
    [InlineData(ScanStatus.Cancelled, typeof(OperationCanceledException))]
    [InlineData(ScanStatus.Failed, typeof(InvalidOperationException))]
    public async Task NewScanner_RunsTheScan(ScanStatus status, Type? expectedException)
    {
        var (manager, scanner, monitor, _) = CreateWithNewScanner();
        var progress = new Progress<double>();
        scanner.Setup(s => s.RunAsync(It.IsAny<ScanRequest>(), It.IsAny<IProgress<double>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ScanRequest r, IProgress<double>? _, CancellationToken _) => new ScanResult { Request = r, Status = status });

        var exception = await Record.ExceptionAsync(() => manager.ValidateMediaLibraryInternal(progress, CancellationToken.None));

        Assert.Equal(expectedException, exception?.GetType());
        scanner.Verify(s => s.RunAsync(It.Is<ScanRequest>(r => r.Mode == ScanMode.Incremental && r.LibraryIds.Count == 0), progress, CancellationToken.None), Times.Once);

        // The scanner itself decides about the monitor.
        monitor.Verify(m => m.Stop(), Times.Never);
    }

    [Fact]
    public async Task NewScanner_WhileItRuns_ScansAgainAfterwards()
    {
        var (manager, scanner, monitor, tasks) = CreateWithNewScanner();
        Assert.False(manager.IsScanRunning);
        scanner.Setup(s => s.IsScanRunning).Returns(true);
        Assert.True(manager.IsScanRunning);

        // It can be past the library that was changed.
        await manager.StartScanInBackground().ConfigureAwait(true);

        tasks.Verify(t => t.QueueScheduledTask<RefreshMediaLibraryTask>(), Times.Once);
        monitor.Verify(m => m.Start(), Times.Once);
    }

    private static (ServerLibraryManager Manager, Mock<ILibraryScanner> Scanner, Mock<ILibraryMonitor> Monitor, Mock<ITaskManager> Tasks) CreateWithNewScanner()
    {
        var fixture = new Fixture().Customize(new AutoMoqCustomization());
        fixture.Register(() => new NamingOptions());
        var configuration = fixture.Freeze<Mock<IServerConfigurationManager>>();
        configuration.Setup(c => c.Configuration).Returns(new ServerConfiguration());
        configuration.Setup(c => c.ApplicationPaths.ProgramDataPath).Returns("/data");
        configuration.Setup(c => c.GetConfiguration("scanner")).Returns(new ScannerOptions { UseNewScanner = true });
        var scanner = new Mock<ILibraryScanner>();
        var monitor = new Mock<ILibraryMonitor>();
        fixture.Inject(new Lazy<ILibraryScanner>(scanner.Object));
        fixture.Inject(new Lazy<ILibraryMonitor>(monitor.Object));
        var tasks = fixture.Freeze<Mock<ITaskManager>>();
        return (fixture.Create<ServerLibraryManager>(), scanner, monitor, tasks);
    }
}
