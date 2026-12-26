using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Api.Controllers;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Moq;
using Xunit;

namespace Jellyfin.Api.Tests.Controllers;

public class ScannerControllerTests
{
    [Fact]
    public void GetScanExclusions_ReturnsRulesAndLibraryExclusions()
    {
        var libraryId = Guid.NewGuid();
        var libraryManager = new Mock<ILibraryManager>();
        libraryManager.Setup(m => m.GetVirtualFolders()).Returns(
        [
            new VirtualFolderInfo { Name = "Movies", ItemId = libraryId.ToString("N"), Locations = ["/media/movies", "/media/more"] },
            new VirtualFolderInfo { Name = "New", Locations = [] }
        ]);

        var result = new ScannerController(libraryManager.Object, [new GlobalRule(), new LibraryRule()], Mock.Of<IServerConfigurationManager>()).GetScanExclusions().Value;

        Assert.NotNull(result);
        Assert.Equal(["Global", "Library"], result.Rules.Select(r => r.Name));
        Assert.Equal(["*.tmp"], result.Rules[0].Patterns);
        Assert.Empty(result.Rules[1].Patterns);

        Assert.Equal(["Movies", "New"], result.Libraries.Select(l => l.LibraryName));
        Assert.Equal(libraryId, result.Libraries[0].LibraryId);
        Assert.Equal(["/media/movies/.ignore", "/media/more/.ignore"], result.Libraries[0].Exclusions.Select(e => e.SourcePath));
        Assert.All(result.Libraries[0].Exclusions, e => Assert.Equal(("*.iso", true), (Assert.Single(e.Patterns), e.ExcludesEverything)));
        Assert.Empty(result.Libraries[1].Exclusions);
    }

    private sealed class GlobalRule : IScanIgnoreRule
    {
        public string Name => "Global";

        public IReadOnlyList<string> Patterns => ["*.tmp"];

        public bool ShouldIgnore(FileSystemMetadata fileInfo, ScanContext context) => false;
    }

    private sealed class LibraryRule : IScanIgnoreRule
    {
        public string Name => "Library";

        public bool ShouldIgnore(FileSystemMetadata fileInfo, ScanContext context) => false;

        public IReadOnlyList<LibraryScanExclusion> GetLibraryExclusions(LibraryScanRoot root)
            => [new LibraryScanExclusion { SourcePath = root.Path + "/.ignore", Patterns = ["*.iso"], ExcludesEverything = true }];
    }
}
