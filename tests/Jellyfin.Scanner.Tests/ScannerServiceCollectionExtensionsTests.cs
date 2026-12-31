using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Scanner.Configuration;
using Jellyfin.Scanner.Orchestration;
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
    public void AddScanner_RegistersScanner()
    {
        var services = new ServiceCollection().AddScanner();

        var descriptor = Assert.Single(services, d => d.ServiceType == typeof(ILibraryScanner));
        Assert.Equal(typeof(LibraryScanner), descriptor.ImplementationType);
        Assert.Contains(services, d => d.ServiceType == typeof(IHostedService));
    }

    [Fact]
    public void AddScanner_ExportedExtensionPoint_IsRegisteredOnce()
    {
        var services = new ServiceCollection().AddScanner([typeof(PluginClassifier), typeof(PluginClassifier), typeof(string)]);

        Assert.Single(services, d => d.ServiceType == typeof(IFileClassificationProvider) && d.ImplementationType == typeof(PluginClassifier));
    }

    [Fact]
    public void AddScanner_IdentityProviderOfPlugin_JoinsTheBuiltInOnes()
    {
        var services = new ServiceCollection().AddScanner([typeof(PluginIdentityProvider)]);

        var types = services.Where(d => d.ServiceType == typeof(IItemIdentityProvider)).Select(d => d.ImplementationType).ToList();
        Assert.Equal(6, types.Count);
        Assert.Contains(typeof(PluginIdentityProvider), types);
    }

    [Fact]
    public void EveryInterceptorInterface_IsAnExtensionPoint()
    {
        var interfaces = typeof(IScanInterceptor).Assembly.GetTypes()
            .Where(t => t.IsInterface && t != typeof(IScanInterceptor) && typeof(IScanInterceptor).IsAssignableFrom(t))
            .ToList();

        Assert.Equal(6, interfaces.Count);
        Assert.Subset(ScannerServiceCollectionExtensions.ExtensionPoints.ToHashSet(), interfaces.ToHashSet());
    }

    [Fact]
    public void SelectSingleImplementation_TwoImplementations_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => ScannerServiceCollectionExtensions.SelectSingleImplementation(
            typeof(ILibraryScanner),
            [typeof(FakeScanner), typeof(OtherFakeScanner)]));
    }

    [Fact]
    public void SelectSingleImplementation_None_ReturnsNull()
    {
        Assert.Null(ScannerServiceCollectionExtensions.SelectSingleImplementation(typeof(IPersistencePlanner), [typeof(FakeScanner)]));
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
    public void ScannerOptions_Defaults_KeepMonitor()
    {
        Assert.True(new ScannerOptions().KeepLibraryMonitorRunning);
    }

    [Fact]
    public void ScannerConfigurationFactory_RegistersScannerKey()
    {
        var store = Assert.Single(new ScannerConfigurationFactory().GetConfigurations());

        Assert.Equal("scanner", store.Key);
        Assert.Equal(typeof(ScannerOptions), store.ConfigurationType);
    }

    private sealed class PluginClassifier : IFileClassificationProvider
    {
        public int Order => 0;

        public string Name => "Plugin";

        public bool CanClassify(ScannedFile file, ScanContext context) => false;

        public ValueTask<IdentificationResult?> ClassifyAsync(ScannedFile file, ScanContext context, CancellationToken cancellationToken)
            => ValueTask.FromResult<IdentificationResult?>(null);
    }

    private sealed class PluginIdentityProvider : IItemIdentityProvider
    {
        public string Name => "Plugin";

        public int Order => 1000;

        public IEnumerable<IdentityKey> GetKeys(ItemIdentity item) => [];
    }

    private class FakeScanner : ILibraryScanner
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

        public IReadOnlyList<ActiveScan> GetScans() => [];

        public Task<ScanResult> QueueScan(ScanRequest request) => throw new NotSupportedException();

        public Task<ScanResult> RunAsync(ScanRequest request, IProgress<double>? progress, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class OtherFakeScanner : FakeScanner
    {
    }
}
