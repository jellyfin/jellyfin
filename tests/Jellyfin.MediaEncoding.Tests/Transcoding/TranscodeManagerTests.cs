using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AutoFixture;
using AutoFixture.AutoMoq;
using MediaBrowser.Common.Telemetry;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Streaming;
using MediaBrowser.MediaEncoding.Transcoding;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using Moq;
using Xunit;

namespace Jellyfin.MediaEncoding.Tests.Transcoding;

public sealed class TranscodeManagerTests : IDisposable
{
    // Nothing else in this assembly transcodes with it, so the gauge reads this test's jobs only.
    private const HardwareAccelerationType Acceleration = HardwareAccelerationType.rkmpp;

    private readonly string _tempPath = Directory.CreateTempSubdirectory("jellyfin-transcode-manager-").FullName;

    public void Dispose()
    {
        Directory.Delete(_tempPath, true);
    }

    [Fact]
    public async Task StartFfMpeg_ProcessExitsWithoutAStopReport_IsNoLongerAnActiveTranscode()
    {
        using var transcodeManager = CreateTranscodeManager();
        using var cancellationTokenSource = new CancellationTokenSource();
        using var state = new StreamState(Mock.Of<IMediaSourceManager>(), TranscodingJobType.Hls, transcodeManager)
        {
            Request = new VideoRequestDto { PlaySessionId = "transcode-manager-tests" },
            MediaSource = new MediaSourceInfo { Id = "transcode-manager-tests" },
            OutputVideoCodec = "copy",
            OutputAudioCodec = "copy"
        };

        var job = await transcodeManager.StartFfMpeg(
            state,
            Path.Combine(_tempPath, "out.m3u8"),
            OperatingSystem.IsWindows() ? "/c exit 0" : "-c \"exit 0\"",
            Guid.Empty,
            TranscodingJobType.Hls,
            cancellationTokenSource);

        Assert.True(job.HasExited);

        // The exit is handled on another thread, which may still be busy with it.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (ReadActiveTranscodes() != 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.Equal(0, ReadActiveTranscodes());
    }

    private static int? ReadActiveTranscodes()
    {
        int? active = null;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (ReferenceEquals(instrument.Meter, JellyfinTelemetry.Meter) && instrument.Name == "jellyfin.transcode.active")
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<int>((_, value, tags, _) =>
        {
            if (tags.Contains(new KeyValuePair<string, object?>("jellyfin.transcode.hardware_acceleration", Acceleration.ToString())))
            {
                active = value;
            }
        });
        listener.Start();
        listener.RecordObservableInstruments();

        return active;
    }

    private TranscodeManager CreateTranscodeManager()
    {
        var fixture = new Fixture().Customize(new AutoMoqCustomization());

        var configuration = fixture.Freeze<Mock<IServerConfigurationManager>>();
        configuration.Setup(c => c.GetConfiguration("encoding")).Returns(new EncodingOptions
        {
            TranscodingTempPath = _tempPath,
            HardwareAccelerationType = Acceleration
        });
        configuration.Setup(c => c.ApplicationPaths.LogDirectoryPath).Returns(_tempPath);

        fixture.Freeze<Mock<IMediaEncoder>>()
            .Setup(e => e.EncoderPath)
            .Returns(OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh");

        return fixture.Create<TranscodeManager>();
    }
}
