using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.LiveTv.Listings;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Model.LiveTv;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.LiveTv.Tests.Listings;

public class ListingsManagerTests
{
    private readonly IWritableOptions<LiveTvOptions> _config;
    private readonly LiveTvOptions _options;
    private readonly IListingsProvider[] _listingsProviders;
    private readonly ILogger<ListingsManager> _logger;
    private readonly ITaskManager _taskManager;
    private readonly ITunerHostManager _tunerHostManager;
    private readonly IServerApplicationPaths _appPaths;

    public ListingsManagerTests()
    {
        _logger = Mock.Of<ILogger<ListingsManager>>();
        _options = new LiveTvOptions();
        var configMock = new Mock<IWritableOptions<LiveTvOptions>>();
        configMock.SetupGet(x => x.Value).Returns(_options);
        configMock.Setup(x => x.Update(It.IsAny<Action<LiveTvOptions>>()))
            .Callback<Action<LiveTvOptions>>(update => update(_options));
        _config = configMock.Object;
        _taskManager = Mock.Of<ITaskManager>();
        _tunerHostManager = Mock.Of<ITunerHostManager>();
        _listingsProviders = new[] { Mock.Of<IListingsProvider>() };
        _appPaths = Mock.Of<IServerApplicationPaths>();
    }

    [Fact]
    public void DeleteListingsProvider_DeletesProvider()
    {
        // Arrange
        var id = "MockId";
        var manager = new ListingsManager(_logger, _config, _taskManager, _tunerHostManager, _listingsProviders, _appPaths);
        _options.ListingProviders = [new ListingsProviderInfo { Id = id }];

        // Act
        manager.DeleteListingsProvider(id);

        // Assert
        Assert.DoesNotContain(
            _options.ListingProviders,
            p => p.Id.Equals(id, StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetProgramsAsync_FirstProviderCannotListChannels_FallsBackToTheNext()
    {
        // Arrange
        var failing = new Mock<IListingsProvider>();
        failing.SetupGet(x => x.Type).Returns("failing");
        failing.Setup(x => x.GetChannels(It.IsAny<ListingsProviderInfo>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("offline"));

        var working = new Mock<IListingsProvider>();
        working.SetupGet(x => x.Type).Returns("working");
        working.Setup(x => x.GetChannels(It.IsAny<ListingsProviderInfo>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ChannelInfo> { new() { Id = "5", Number = "5" } });
        working.Setup(x => x.GetProgramsAsync(It.IsAny<ListingsProviderInfo>(), "5", It.IsAny<DateTime>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { new ProgramInfo { Id = "p1" } });

        _options.ListingProviders =
        [
            new ListingsProviderInfo { Id = "a", Type = "failing" },
            new ListingsProviderInfo { Id = "b", Type = "working" }
        ];

        var manager = new ListingsManager(_logger, _config, _taskManager, _tunerHostManager, [failing.Object, working.Object], _appPaths);

        // Act
        var programs = await manager.GetProgramsAsync(
            new ChannelInfo { Id = "5", Number = "5", TunerHostId = "tuner" },
            DateTime.UtcNow,
            DateTime.UtcNow.AddDays(1),
            CancellationToken.None);

        // Assert
        Assert.Single(programs);
    }
}
