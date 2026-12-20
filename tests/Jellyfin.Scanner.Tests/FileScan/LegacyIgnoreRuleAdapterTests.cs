using System.IO;
using System.Linq;
using Jellyfin.Scanner.FileScan.Ignore;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Resolvers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.FileScan;

public class LegacyIgnoreRuleAdapterTests
{
    [Fact]
    public void AddScanner_PluginIgnoreRule_TakesPart()
    {
        var fileSystem = new InMemoryFileSystem();
        using var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IFileSystem>(fileSystem)
            .AddSingleton(Mock.Of<IServerApplicationPaths>(p => p.RootFolderPath == "/server/root"))
            .AddScanner([typeof(PluginRule)])
            .BuildServiceProvider();

        var ruleSet = services.GetRequiredService<ScanIgnoreRuleSet>();
        var context = ScanContextFactory.Create(fileSystem, Path.GetFullPath("/media"));

        Assert.True(ruleSet.ShouldIgnore(ScanContextFactory.Entry(Path.GetFullPath("/media/Blocked/Movie.mkv")), context));
        Assert.False(ruleSet.ShouldIgnore(ScanContextFactory.Entry(Path.GetFullPath("/media/Allowed/Movie.mkv")), context));
        Assert.True(ruleSet.ShouldIgnore(ScanContextFactory.Entry(Path.GetFullPath("/media/Allowed/small.jpg")), context));
        Assert.Equal(3, services.GetServices<IScanIgnoreRule>().Count());
        Assert.Contains(services.GetServices<IScanIgnoreRule>(), r => r.Name == typeof(PluginRule).FullName);
    }

    private sealed class PluginRule : IResolverIgnoreRule
    {
        public bool ShouldIgnore(FileSystemMetadata fileInfo, BaseItem? parent)
            => parent is Folder { Name: "Blocked" } folder && folder.Path == Path.GetFullPath("/media/Blocked");
    }
}
