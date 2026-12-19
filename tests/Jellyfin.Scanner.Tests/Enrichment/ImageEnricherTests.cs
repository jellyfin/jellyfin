using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Scanner.Tests.Baseline;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Scanner.Tests.Enrichment;

[Collection(LegacyScannerTests.Name)]
public sealed class ImageEnricherTests
{
    private const string PosterPath = EnrichmentHost.LibraryPath + "/Movie/poster.jpg";

    private readonly FakeDynamicImageProvider _dynamicImages = new(ImageType.Thumb);
    private readonly FakeRemoteImageProvider _remoteImages = new(ImageType.Primary, ImageType.Thumb, ImageType.Logo);

    [Fact]
    public async Task Enrich_NewItem_LocalThenDynamicThenRemote()
    {
        using var host = CreateHost(PosterPath);

        var result = await host.EnrichAsync(EnrichmentHost.Identify(host.CreateItem<Movie>("Movie/Movie.mkv")));

        Assert.Equal([(ImageType.Thumb, "dynamic"), (ImageType.Logo, "remote https://images.example/Logo.jpg")], host.SavedImages);
        Assert.Equal(
            [(ImageType.Primary, PosterPath), (ImageType.Thumb, GetSavedPath(result, ImageType.Thumb)), (ImageType.Logo, GetSavedPath(result, ImageType.Logo))],
            result.Images.Select(i => (i.Type, i.Path)));
        Assert.True(result.ImagesChanged);
        Assert.Empty(host.Writes);
        Assert.Empty(host.Errors);
    }

    [Fact]
    public async Task Enrich_KnownItemWithImages_AsksNobody()
    {
        // Not a local file, because whether those still exist is checked on the disk.
        const string Url = "https://images.example/stored.jpg";
        using var host = CreateHost();
        AddStored(host, Url);

        var result = await host.EnrichAsync(EnrichmentHost.Identify(host.CreateItem<Movie>("Movie/Movie.mkv"), FileChangeKind.Unchanged));

        Assert.Equal((0, 0), (_dynamicImages.Calls, _remoteImages.Calls));
        Assert.Equal(Url, Assert.Single(result.Images).Path);
        Assert.False(result.ImagesChanged);
    }

    [Fact]
    public async Task Enrich_LocalImageAdded_IsFoundWithoutOthers()
    {
        using var host = CreateHost(PosterPath);
        AddStored(host, null);

        var result = await host.EnrichAsync(EnrichmentHost.Identify(host.CreateItem<Movie>("Movie/Movie.mkv"), FileChangeKind.Unchanged));

        Assert.Equal(PosterPath, Assert.Single(result.Images).Path);
        Assert.True(result.ImagesChanged);
        Assert.Equal(0, _remoteImages.Calls);
    }

    [Fact]
    public async Task Enrich_LocalImageDeleted_IsRemoved()
    {
        using var host = CreateHost();
        AddStored(host, PosterPath);

        var result = await host.EnrichAsync(EnrichmentHost.Identify(host.CreateItem<Movie>("Movie/Movie.mkv"), FileChangeKind.Unchanged));

        Assert.Empty(result.Images);
        Assert.True(result.ImagesChanged);
    }

    [Fact]
    public async Task Enrich_ReplaceImages_DownloadsAgain()
    {
        using var host = CreateHost();
        AddStored(host, "/server/metadata/old.jpg");
        host.FileSystem.AddFile("/server/metadata/old.jpg");
        var options = new ScanRefreshOptions { ImageRefreshMode = MetadataRefreshMode.FullRefresh, ReplaceAllImages = true };

        var result = await host.EnrichAsync(EnrichmentHost.Identify(host.CreateItem<Movie>("Movie/Movie.mkv"), FileChangeKind.Unchanged), host.CreateOptions(options));

        Assert.Equal(GetSavedPath(result, ImageType.Primary), result.Images.Single(i => i.Type == ImageType.Primary).Path);
        Assert.Contains((ImageType.Primary, "remote https://images.example/Primary.jpg"), host.SavedImages);
    }

    [Fact]
    public async Task Enrich_OnlineProvidersDisabled_NoRemoteImages()
    {
        using var host = CreateHost();
        var options = host.CreateOptions(new ScanRefreshOptions { EnableRemoteProviders = false });

        var result = await host.EnrichAsync(EnrichmentHost.Identify(host.CreateItem<Movie>("Movie/Movie.mkv")), options);

        Assert.Equal(0, _remoteImages.Calls);
        Assert.Equal(ImageType.Thumb, Assert.Single(result.Images).Type);
    }

    [Fact]
    public async Task Enrich_LocalImageProviderFails_IsTriedAgainInNextScan()
    {
        var broken = new FakeLocalImageProvider(_ => throw new System.IO.IOException("The share is offline."));
        using var host = new EnrichmentHost([broken, _remoteImages]);

        var result = await host.EnrichAsync(EnrichmentHost.Identify(host.CreateItem<Movie>("Movie/Movie.mkv")));

        // Otherwise online images would replace the local ones that could not be read.
        Assert.Equal(0, _remoteImages.Calls);
        Assert.Equal(default, result.Item.DateLastRefreshed);
        Assert.Single(host.Errors);
    }

    [Fact]
    public async Task Enrich_LocalMetadataNamesImage_IsDownloaded()
    {
        var local = new FakeLocalProvider<Movie>("Local", _ => new MetadataResult<Movie>
        {
            HasMetadata = true,
            Item = new Movie(),
            RemoteImages = [("https://nfo.example/poster.jpg", ImageType.Primary)]
        });
        using var host = new EnrichmentHost([local, _remoteImages]);

        var result = await host.EnrichAsync(EnrichmentHost.Identify(host.CreateItem<Movie>("Movie/Movie.mkv")));

        Assert.Contains((ImageType.Primary, "https://nfo.example/poster.jpg"), host.SavedImages);
        Assert.DoesNotContain(host.SavedImages, i => i.Source == "remote https://images.example/Primary.jpg");
        Assert.Contains(result.Images, i => i.Type == ImageType.Primary);
    }

    private static void AddStored(EnrichmentHost host, string? imagePath)
    {
        var stored = host.CreateItem<Movie>("Movie/Movie.mkv", m => m.DateLastRefreshed = new(2020, 1, 1, 0, 0, 0, System.DateTimeKind.Utc));
        if (imagePath is not null)
        {
            stored.ImageInfos = [new ItemImageInfo { Type = ImageType.Primary, Path = imagePath, DateModified = InMemoryFileSystem.Timestamp }];
        }

        host.Library.Items.Add(stored);
    }

    private static string GetSavedPath(EnrichedItem item, ImageType type) => ProviderManagerWithoutDisk.GetPath(item.Item, type);

    private EnrichmentHost CreateHost(params string[] localImages)
    {
        var localProvider = new FakeLocalImageProvider(_ => localImages.Select(p => new LocalImageInfo
        {
            Type = ImageType.Primary,
            FileInfo = new() { FullName = p, Exists = true, LastWriteTimeUtc = InMemoryFileSystem.Timestamp }
        }));
        var host = new EnrichmentHost([localProvider, _dynamicImages, _remoteImages]);
        foreach (var path in localImages)
        {
            host.FileSystem.AddFile(path);
        }

        return host;
    }
}
