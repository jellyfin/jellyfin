using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.LiveTv.TunerHosts;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.LiveTv;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.LiveTv.Tests;

public class BaseTunerHostTests
{
    [Fact]
    public async Task GetChannelStream_BusyTuner_FallsBackToNextTuner()
    {
        var stream = Mock.Of<ILiveStream>();
        var host = new TestTunerHost(
            Task.FromException<ILiveStream>(new TunerCapacityReachedException()),
            Task.FromResult(stream));

        Assert.Same(stream, await host.Tune());
    }

    [Fact]
    public async Task GetChannelStream_AllEligibleTunersBusy_ReportsCapacityConflict()
    {
        var busy = Task.FromException<ILiveStream>(new TunerCapacityReachedException());
        var host = new TestTunerHost(busy, busy);

        await Assert.ThrowsAsync<TunerCapacityReachedException>(host.Tune);
    }

    [Fact]
    public async Task GetChannelStream_NoHosts_DoesNotReportCapacityConflict()
    {
        await Assert.ThrowsAsync<LiveTvConflictException>(new TestTunerHost().Tune);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetChannelStream_UpstreamError_DoesNotReportCapacityConflict(bool anotherTunerIsBusy)
    {
        var unavailable = Task.FromException<ILiveStream>(new IOException("Upstream unavailable"));
        var host = anotherTunerIsBusy
            ? new TestTunerHost(Task.FromException<ILiveStream>(new TunerCapacityReachedException()), unavailable)
            : new TestTunerHost(unavailable);

        await Assert.ThrowsAsync<LiveTvConflictException>(host.Tune);
    }

    private sealed class TestTunerHost(params Task<ILiveStream>[] attempts)
        : BaseTunerHost(Mock.Of<IServerConfigurationManager>(), NullLogger<BaseTunerHost>.Instance, Mock.Of<IFileSystem>())
    {
        private const string TestChannelId = "test_1";
        private readonly Queue<Task<ILiveStream>> _attempts = new(attempts);

        public override string Type => "test";

        public Task<ILiveStream> Tune()
            => GetChannelStream(TestChannelId, string.Empty, [], CancellationToken.None);

        protected override IList<TunerHostInfo> GetTunerHosts()
            => _attempts.Select(_ => new TunerHostInfo { Id = Guid.NewGuid().ToString("N") }).ToList();

        protected override Task<List<ChannelInfo>> GetChannelsInternal(TunerHostInfo tuner, CancellationToken cancellationToken)
            => Task.FromResult<List<ChannelInfo>>([new() { Id = TestChannelId }]);

        protected override Task<List<MediaSourceInfo>> GetChannelStreamMediaSources(TunerHostInfo tuner, ChannelInfo channel, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        protected override Task<ILiveStream> GetChannelStream(
            TunerHostInfo tunerHost,
            ChannelInfo channel,
            string streamId,
            IList<ILiveStream> currentLiveStreams,
            CancellationToken cancellationToken)
            => _attempts.Dequeue();
    }
}
