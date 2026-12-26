using System;
using System.IO;
using System.Linq;
using Jellyfin.Scanner.Orchestration.Pipeline;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Configuration;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Orchestration;

/// <summary>
/// What the items of a scan that is limited to a folder get of its refresh options.
/// </summary>
public class EnrichmentSettingsTests
{
    private static readonly string _root = Path.Combine(FixtureLibrary.MemoryRoot, "media");
    private static readonly ScanRefreshOptions _replaceAll = new()
    {
        MetadataRefreshMode = MetadataRefreshMode.FullRefresh,
        ImageRefreshMode = MetadataRefreshMode.FullRefresh,
        ReplaceAllMetadata = true,
        ReplaceAllImages = true,
        RegenerateTrickplay = true
    };

    private static readonly ScanRefreshOptions _validate = new() { MetadataRefreshMode = MetadataRefreshMode.ValidationOnly, ImageRefreshMode = MetadataRefreshMode.ValidationOnly };

    [Theory]
    [InlineData(null, "Naruto", true)]
    [InlineData("Naruto/Season 2", "Naruto/Season 2", true)]
    [InlineData("Naruto/Season 2", "Naruto/Season 2/Naruto S02E01.mkv", true)]
    [InlineData("Naruto/Season 2", "Naruto", false)]
    [InlineData("Naruto/Season 2", "Naruto/Season 20", false)]
    [InlineData("Naruto/Season 2", "Naruto/Season 1/Naruto S01E01.mkv", false)]
    [InlineData("", "Naruto", true)]
    public void Create_OutsideOfTheFolder_ReplacesNothing(string? folder, string path, bool isReplaced)
        => Assert.Equal(isReplaced ? _replaceAll : _validate, Create(folder, _replaceAll, path));

    // They have no path that tells where they are.
    [Theory]
    [InlineData("Naruto", true, "Naruto")]
    [InlineData("Naruto/More", false, "Naruto")]
    [InlineData("Naruto/More", true, "Naruto", "Naruto/More")]
    [InlineData("Naruto", false)]
    [InlineData("", true)]
    public void Create_ForSomethingWithoutAFolder_DependsOnWhatItIsIn(string folder, bool isReplaced, params string[] containers)
        => Assert.Equal(isReplaced ? _replaceAll : _validate, Create(folder, _replaceAll, null, containers));

    [Fact]
    public void Create_ForSomethingNewOutsideOfTheFolder_LooksForItsMetadata()
        => Assert.Equal(ScanRefreshOptions.Default, Create("Naruto/Season 2", _replaceAll, "Naruto", isNew: true));

    // For example, an album looks for its metadata again if it has a new song.
    [Fact]
    public void Create_InANormalScan_IsTheSameEverywhere()
        => Assert.Equal(ScanRefreshOptions.Default, Create("Naruto/Season 2", ScanRefreshOptions.Default, "Naruto"));

    [Fact]
    public void Create_OutsideOfTheFolder_DoesNotDoMoreThanRequested()
    {
        var images = new ScanRefreshOptions { MetadataRefreshMode = MetadataRefreshMode.None, ReplaceAllImages = true, EnableRemoteProviders = false };

        Assert.Equal(images with { ReplaceAllImages = false }, Create("Naruto/Season 2", images, "Naruto", isNew: true));
    }

    private static ScanRefreshOptions Create(string? folder, ScanRefreshOptions options, string? path, string[]? containers = null, bool isNew = false)
    {
        var root = new LibraryScanRoot { LibraryId = Guid.NewGuid(), Path = _root, StartPath = folder is null ? null : GetPath(folder), LibraryOptions = new LibraryOptions() };
        var context = new ScanContext(new ScanRequest { Mode = ScanMode.ScanAll, RefreshOptions = options }, root, Mock.Of<FileScanScope>(), Mock.Of<IDirectoryService>());
        var item = new IdentifiedItem
        {
            Item = new Season { Path = path is null ? null : GetPath(path), DateLastRefreshed = isNew ? default : InMemoryFileSystem.Timestamp },
            Containers = (containers ?? []).Select(c => new ContainerInfo { Key = ContainerKey.FromPath(ContainerKind.Folder, GetPath(c)), Item = new Folder { Path = GetPath(c) } }).ToList()
        };
        return EnrichmentSettings.Create(new ScanItem(item, context), new InMemoryFileSystem()).RefreshOptions;
    }

    private static string GetPath(string relativePath) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(relativePath, _root));
}
