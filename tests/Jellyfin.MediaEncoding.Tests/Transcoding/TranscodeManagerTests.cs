using System;
using System.Diagnostics;
using System.Threading.Tasks;
using AutoFixture;
using AutoFixture.AutoMoq;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Streaming;
using MediaBrowser.MediaEncoding.Transcoding;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Dto;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.MediaEncoding.Tests.Transcoding;

public class TranscodeManagerTests
{
    private static TranscodeManager CreateManager()
    {
        var fixture = new Fixture().Customize(new AutoMoqCustomization { ConfigureMembers = true });
        fixture.Freeze<Mock<IServerConfigurationManager>>()
            .Setup(x => x.GetConfiguration("encoding"))
            .Returns(new EncodingOptions());
        return fixture.Create<TranscodeManager>();
    }

    [Theory]
    [InlineData(TranscodingJobType.Hls, true)]
    [InlineData(TranscodingJobType.Progressive, false)]
    public async Task OnFfMpegProcessExited_RestartsKillTimerOnlyForHls(TranscodingJobType type, bool expected)
    {
        using var manager = CreateManager();
        using var process = Process.Start(new ProcessStartInfo("dotnet", "--version") { RedirectStandardOutput = true })!;
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        using var job = new TranscodingJob(NullLogger<TranscodingJob>.Instance) { Type = type };
        using var state = new StreamState(Mock.Of<IMediaSourceManager>(), type, manager)
        {
            MediaSource = new MediaSourceInfo(),
            Request = new VideoRequestDto()
        };

        manager.OnFfMpegProcessExited(process, job, state);

        Assert.True(job.HasExited);
        Assert.Equal(expected, job.LastPingDate != default);
    }
}
