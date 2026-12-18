using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Configuration;
using Jellyfin.Scanner.Placeholders;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Jellyfin.Scanner.Tests;

public class ScannerServiceCollectionExtensionsTests
{
    [Fact]
    public void AddScanner_WithoutOrchestrator_RegistersPlaceholderScanner()
    {
        var services = new ServiceCollection().AddScanner();

        var descriptor = Assert.Single(services, d => d.ServiceType == typeof(ILibraryScanner));
        Assert.Equal(typeof(PlaceholderLibraryScanner), descriptor.ImplementationType);
        Assert.Contains(services, d => d.ServiceType == typeof(IHostedService));
    }

    [Fact]
    public void AddScanner_ExportedExtensionPoint_IsRegisteredOnce()
    {
        var services = new ServiceCollection().AddScanner([typeof(PluginClassifier), typeof(PluginClassifier), typeof(string)]);

        var descriptor = Assert.Single(services, d => d.ServiceType == typeof(IFileClassificationProvider));
        Assert.Equal(typeof(PluginClassifier), descriptor.ImplementationType);
    }

    [Fact]
    public void SelectSingleImplementation_PrefersRealOverPlaceholder()
    {
        var selected = ScannerServiceCollectionExtensions.SelectSingleImplementation(
            typeof(ILibraryScanner),
            [typeof(PlaceholderLibraryScanner), typeof(RealScanner)]);

        Assert.Equal(typeof(RealScanner), selected);
    }

    [Fact]
    public void SelectSingleImplementation_TwoRealImplementations_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => ScannerServiceCollectionExtensions.SelectSingleImplementation(
            typeof(ILibraryScanner),
            [typeof(RealScanner), typeof(OtherRealScanner)]));
    }

    [Fact]
    public void SelectSingleImplementation_None_ReturnsNull()
    {
        Assert.Null(ScannerServiceCollectionExtensions.SelectSingleImplementation(typeof(IPersistencePlanner), [typeof(RealScanner)]));
    }

    [Theory]
    [InlineData(ScanStage.FileScan, 1)]
    [InlineData(ScanStage.Enrichment, 4)]
    [InlineData(ScanStage.Persistence, 1)]
    [InlineData(ScanStage.PostProcessing, 1)]
    public void GetMaxDegreeOfParallelism_Defaults(ScanStage stage, int expected)
    {
        Assert.Equal(expected, new ScannerOptions().GetMaxDegreeOfParallelism(stage));
    }

    [Fact]
    public void GetMaxDegreeOfParallelism_IdentificationDefaultsToProcessorCount()
    {
        Assert.Equal(Environment.ProcessorCount, new ScannerOptions().GetMaxDegreeOfParallelism(ScanStage.Identification));
    }

    [Fact]
    public void ScannerOptions_Defaults_KeepLegacyScannerAndMonitor()
    {
        var options = new ScannerOptions();

        Assert.False(options.UseNewScanner);
        Assert.True(options.KeepLibraryMonitorRunning);
    }

    [Fact]
    public void ScannerConfigurationFactory_RegistersScannerKey()
    {
        var store = Assert.Single(new ScannerConfigurationFactory().GetConfigurations());

        Assert.Equal("scanner", store.Key);
        Assert.Equal(typeof(ScannerOptions), store.ConfigurationType);
    }

    [Fact]
    public async Task PlaceholderScanner_ReportsFailureWithoutWork()
    {
        var scanner = new PlaceholderLibraryScanner(Microsoft.Extensions.Logging.Abstractions.NullLogger<PlaceholderLibraryScanner>.Instance);
        var request = new ScanRequest();

        var result = await scanner.RunAsync(request, null, CancellationToken.None);

        Assert.Equal(ScanStatus.Failed, result.Status);
        Assert.Same(request, result.Request);
        Assert.False(scanner.IsScanRunning);
    }

    private sealed class PluginClassifier : IFileClassificationProvider
    {
        public int Order => 0;

        public string Name => "Plugin";

        public bool CanClassify(ScannedFile file, ScanContext context) => false;

        public ValueTask<IdentificationResult?> ClassifyAsync(ScannedFile file, ScanContext context, CancellationToken cancellationToken)
            => ValueTask.FromResult<IdentificationResult?>(null);
    }

    private class RealScanner : ILibraryScanner
    {
        public event EventHandler<ScanProgressEventArgs>? ProgressChanged
        {
            add { }
            remove { }
        }

        public event EventHandler<ScanCompletedEventArgs>? ScanCompleted
        {
            add { }
            remove { }
        }

        public bool IsScanRunning => false;

        public Task<ScanResult> QueueScan(ScanRequest request) => throw new NotSupportedException();

        public Task<ScanResult> RunAsync(ScanRequest request, IProgress<double>? progress, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class OtherRealScanner : RealScanner
    {
    }
}
