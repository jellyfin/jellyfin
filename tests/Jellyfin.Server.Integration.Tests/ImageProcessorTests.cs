using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Jellyfin.Drawing;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Server.Integration.Tests;

public sealed class ImageProcessorTests : IDisposable
{
    private const string CacheRoot = "image-cache";
    private const string OriginalPath = "/media/poster.jpg";
    private const string NoOverlayCacheKey = "/media/poster.jpg,quality=90,datemodified=638800000000000000,f=Jpg,width=200,height=300,maxwidth=400,maxheight=500,fillwidth=600,fillheight=700,blur=2,b=000000,fl=layer,v=4";
    private static readonly DateTime _dateModified = new(638800000000000000, DateTimeKind.Utc);
    private readonly ImageProcessor _imageProcessor;

    public ImageProcessorTests()
    {
        var applicationPaths = new Mock<IServerApplicationPaths>();
        applicationPaths.SetupGet(paths => paths.ImageCachePath).Returns(CacheRoot);

        var configurationManager = new Mock<IServerConfigurationManager>();
        configurationManager
            .SetupGet(manager => manager.Configuration)
            .Returns(new ServerConfiguration { ParallelImageEncodingLimit = 1 });

        _imageProcessor = new ImageProcessor(
            NullLogger<ImageProcessor>.Instance,
            applicationPaths.Object,
            Mock.Of<IFileSystem>(),
            Mock.Of<IImageEncoder>(),
            configurationManager.Object);
    }

    [Fact]
    public void GetCacheFilePath_DifferentOverlayTypes_ReturnDifferentPaths()
    {
        var percentPlayedPath = GetCacheFilePath(percentPlayed: 1);
        var unwatchedCountPath = GetCacheFilePath(unwatchedCount: 1);

        Assert.NotEqual(percentPlayedPath, unwatchedCountPath);
    }

    [Fact]
    public void GetCacheFilePath_DifferentPercentPlayedValues_ReturnDifferentPaths()
    {
        var firstPath = GetCacheFilePath(percentPlayed: 12.5);
        var secondPath = GetCacheFilePath(percentPlayed: 75.5);

        Assert.NotEqual(firstPath, secondPath);
    }

    [Fact]
    public void GetCacheFilePath_DifferentUnwatchedCountValues_ReturnDifferentPaths()
    {
        var firstPath = GetCacheFilePath(unwatchedCount: 1);
        var secondPath = GetCacheFilePath(unwatchedCount: 2);

        Assert.NotEqual(firstPath, secondPath);
    }

    [Fact]
    public void GetCacheFilePath_DifferentCultures_ReturnSamePath()
    {
        var originalCulture = CultureInfo.CurrentCulture;

        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            var expectedPath = GetCacheFilePath(percentPlayed: 12.5);

            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var actualPath = GetCacheFilePath(percentPlayed: 12.5);

            Assert.Equal(expectedPath, actualPath);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public void GetCacheFilePath_NoOverlay_UsesVersionFourWithExistingSerialization()
    {
        var expectedPath = _imageProcessor.GetCachePath(
            Path.Combine(CacheRoot, "resized-images"),
            NoOverlayCacheKey,
            ".jpg");

        Assert.Equal(expectedPath, GetCacheFilePath());
    }

    [Fact]
    public async Task ProcessImage_PhotoAlbum_UsesImageOrientation()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var originalPath = Path.Combine(directory.FullName, "folder.jpg");
            await File.WriteAllBytesAsync(originalPath, [0xff, 0xd8, 0xff, 0xd9], TestContext.Current.CancellationToken);
            var applicationPaths = new Mock<IServerApplicationPaths>();
            applicationPaths.SetupGet(paths => paths.ImageCachePath).Returns(directory.FullName);
            var configurationManager = new Mock<IServerConfigurationManager>();
            configurationManager.SetupGet(manager => manager.Configuration)
                .Returns(new ServerConfiguration { ParallelImageEncodingLimit = 1 });
            var encoder = new Mock<IImageEncoder>();
            encoder.SetupGet(x => x.SupportsImageEncoding).Returns(true);
            encoder.SetupGet(x => x.SupportedOutputFormats).Returns([ImageFormat.Jpg]);
            encoder.Setup(x => x.EncodeImage(
                    It.IsAny<string>(),
                    It.IsAny<DateTime>(),
                    It.IsAny<string>(),
                    It.IsAny<bool>(),
                    It.IsAny<ImageOrientation?>(),
                    It.IsAny<int>(),
                    It.IsAny<ImageProcessingOptions>(),
                    It.IsAny<ImageFormat>()))
                .Returns(originalPath);
            using var processor = new ImageProcessor(
                NullLogger<ImageProcessor>.Instance,
                applicationPaths.Object,
                Mock.Of<IFileSystem>(),
                encoder.Object,
                configurationManager.Object);
            var options = new ImageProcessingOptions
            {
                Item = new PhotoAlbum(),
                Image = new ItemImageInfo { Path = originalPath, DateModified = _dateModified, Width = 100, Height = 50 },
                Width = 25,
                Quality = 90,
                SupportedOutputFormats = [ImageFormat.Jpg]
            };

            await processor.ProcessImage(options);

            encoder.Verify(
                x => x.EncodeImage(
                    originalPath,
                    _dateModified,
                    It.IsAny<string>(),
                    true,
                    null,
                    90,
                    options,
                    ImageFormat.Jpg),
                Times.Once);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact]
    public void GetCacheFilePath_PhotoAlbum_DiffersFromUnorientedImage()
    {
        var options = new ImageProcessingOptions { Width = 25, Quality = 90 };
        var originalCachePath = _imageProcessor.GetCacheFilePath(OriginalPath, _dateModified, ImageFormat.Jpg, options);
        options.Item = new PhotoAlbum();
        var albumCachePath = _imageProcessor.GetCacheFilePath(OriginalPath, _dateModified, ImageFormat.Jpg, options);

        Assert.NotEqual(originalCachePath, albumCachePath);
    }

    public void Dispose()
    {
        _imageProcessor.Dispose();
    }

    private string GetCacheFilePath(double percentPlayed = 0, int? unwatchedCount = null)
    {
        var options = new ImageProcessingOptions
        {
            Width = 200,
            Height = 300,
            MaxWidth = 400,
            MaxHeight = 500,
            FillWidth = 600,
            FillHeight = 700,
            Quality = 90,
            PercentPlayed = percentPlayed,
            UnplayedCount = unwatchedCount,
            Blur = 2,
            BackgroundColor = "000000",
            ForegroundLayer = "layer"
        };

        return _imageProcessor.GetCacheFilePath(
            OriginalPath,
            _dateModified,
            ImageFormat.Jpg,
            options);
    }
}
