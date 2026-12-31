using System.Linq;
using Jellyfin.Server.Implementations.Users;
using MediaBrowser.Controller.Scanning;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Jellyfin.Server.Integration.Tests;

public sealed class HostedServiceRegistrationTests : IClassFixture<JellyfinApplicationFactory>
{
    private readonly JellyfinApplicationFactory _factory;

    public HostedServiceRegistrationTests(JellyfinApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public void DeviceAccessHost_IsRegisteredAsHostedService()
    {
        _ = _factory.CreateClient();

        var hostedServices = _factory.Services.GetServices<IHostedService>();

        Assert.Contains(hostedServices, service => service is DeviceAccessHost);
    }

    [Fact]
    public void PostProcessing_HasAHandlerForEachJobTypeAndAWorker()
    {
        _ = _factory.CreateClient();

        Assert.Equal(7, _factory.Services.GetServices<IPostProcessingJobHandler>().Select(h => h.JobType).Distinct().Count());
        Assert.Contains(_factory.Services.GetServices<IHostedService>(), service => service.GetType().Name == "PostProcessingWorker");
    }
}
