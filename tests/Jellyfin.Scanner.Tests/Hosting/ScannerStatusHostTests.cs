using System;
using System.Threading.Tasks;
using Jellyfin.Scanner.Hosting;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Model.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Hosting;

public class ScannerStatusHostTests
{
    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task StartAsync_WarnsOnlyWhenNewScannerIsEnabled(bool useNewScanner, int expectedWarnings)
    {
        var configuration = new Mock<IConfigurationManager>();
        configuration.Setup(c => c.GetConfiguration("scanner")).Returns(new ScannerOptions { UseNewScanner = useNewScanner });
        var logger = new Mock<ILogger<ScannerStatusHost>>();
        var host = new ScannerStatusHost(configuration.Object, logger.Object);

        await host.StartAsync(TestContext.Current.CancellationToken);

        logger.Verify(
            l => l.Log(LogLevel.Warning, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Exactly(expectedWarnings));
    }
}
