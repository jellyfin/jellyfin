using System;
using System.IO;
using System.Net.Http;
using Jellyfin.LiveTv.Recordings;
using Jellyfin.LiveTv.Timers;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.LiveTv;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace Jellyfin.LiveTv.Tests.Recordings;

public sealed class RecordingsManagerTests : IDisposable
{
    private readonly Mock<ILibraryManager> _libraryManager = new();
    private readonly RecordingsManager _manager;
    private LiveTvOptions _options = new() { RecordingPath = "/old recordings" };
    private Action<LiveTvOptions, string?>? _listener;

    public RecordingsManagerTests()
    {
        _libraryManager.Setup(l => l.GetVirtualFolders()).Returns([]);

        var writableOptions = new Mock<IWritableOptions<LiveTvOptions>>();
        writableOptions.Setup(o => o.Value).Returns(() => _options);
        var optionsMonitor = new Mock<IOptionsMonitor<LiveTvOptions>>();
        optionsMonitor.Setup(o => o.CurrentValue).Returns(() => _options);
        optionsMonitor.Setup(o => o.OnChange(It.IsAny<Action<LiveTvOptions, string?>>()))
            .Callback<Action<LiveTvOptions, string?>>(listener => _listener = listener)
            .Returns(Mock.Of<IDisposable>());
        var paths = Mock.Of<IServerApplicationPaths>(p => p.DataPath == Path.GetTempPath());

        _manager = new RecordingsManager(
            NullLogger<RecordingsManager>.Instance,
            writableOptions.Object,
            optionsMonitor.Object,
            Options.Create(new ServerConfiguration()),
            paths,
            Options.Create(new EncodingOptions()),
            Mock.Of<IHttpClientFactory>(),
            Mock.Of<IFileSystem>(),
            _libraryManager.Object,
            Mock.Of<ILibraryMonitor>(),
            Mock.Of<IProviderManager>(),
            Mock.Of<IMediaEncoder>(),
            Mock.Of<IMediaSourceManager>(),
            Mock.Of<IStreamHelper>(),
            new TimerManager(NullLogger<TimerManager>.Instance, paths),
            new SeriesTimerManager(NullLogger<SeriesTimerManager>.Instance, paths),
            new RecordingsMetadataManager(
                NullLogger<RecordingsMetadataManager>.Instance,
                optionsMonitor.Object,
                Mock.Of<IOptionsMonitor<XbmcMetadataOptions>>(),
                _libraryManager.Object,
                Mock.Of<ISchedulesDirectService>()));
    }

    [Fact]
    public void SettingsReloaded_RecordingPathUnchanged_DoesNotCreateRecordingFolders()
    {
        // Saving any setting reloads all of them, so this listener also runs when live TV is not involved.
        Reload("/old recordings");

        _libraryManager.Verify(l => l.GetVirtualFolders(), Times.Never);
    }

    [Fact]
    public void SettingsReloaded_RecordingPathChanged_CreatesRecordingFoldersOnce()
    {
        // The listeners run several times for one save, at first with the previous values.
        Reload("/old recordings");
        Reload("/new recordings");
        Reload("/new recordings");

        _libraryManager.Verify(l => l.GetVirtualFolders(), Times.Once);
    }

    public void Dispose()
    {
        _manager.Dispose();
    }

    private void Reload(string recordingPath)
    {
        _options = new LiveTvOptions { RecordingPath = recordingPath };
        Assert.NotNull(_listener);
        _listener(_options, null);
    }
}
