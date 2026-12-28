#pragma warning disable CS0618 // Obsolete APIs are under test

using System;
using System.IO;
using System.Threading.Tasks;
using Jellyfin.Api.Controllers;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Server.Implementations.Users;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.LiveTv;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Api.Tests.Controllers;

public class GetUserImageLegacyTests
{
    [Fact]
    public async Task GetUserImageLegacy_ForwardsClampedMaxWidthAndMaxHeightToImageProcessor()
    {
        await RunLegacyEndpointAsync(
            originalWidth: 800,
            originalHeight: 700,
            async (controller, userId, capture) =>
            {
                await controller.GetUserImageLegacy(
                    userId,
                    ImageType.Primary,
                    tag: "abc",
                    format: ImageFormat.Png,
                    maxWidth: 600,
                    maxHeight: 500,
                    percentPlayed: null,
                    unplayedCount: null,
                    width: null,
                    height: null,
                    quality: null,
                    fillWidth: null,
                    fillHeight: null,
                    blur: null,
                    backgroundColor: null,
                    foregroundLayer: null,
                    imageIndex: 0);

                var capturedOptions = capture.Options;
                Assert.NotNull(capturedOptions);
                Assert.Equal(600, capturedOptions.MaxWidth);
                Assert.Equal(500, capturedOptions.MaxHeight);
            });
    }

    [Fact]
    public async Task GetUserImageLegacy_ClampMaxDimensionsToOriginalImageSize()
    {
        await RunLegacyEndpointAsync(
            originalWidth: 400,
            originalHeight: 300,
            async (controller, userId, capture) =>
            {
                await controller.GetUserImageLegacy(
                    userId,
                    ImageType.Primary,
                    tag: "abc",
                    format: ImageFormat.Png,
                    maxWidth: 10_000,
                    maxHeight: 9_000,
                    percentPlayed: null,
                    unplayedCount: null,
                    width: null,
                    height: null,
                    quality: null,
                    fillWidth: null,
                    fillHeight: null,
                    blur: null,
                    backgroundColor: null,
                    foregroundLayer: null,
                    imageIndex: 0);

                var capturedOptions = capture.Options;
                Assert.NotNull(capturedOptions);
                Assert.Equal(400, capturedOptions.MaxWidth);
                Assert.Equal(300, capturedOptions.MaxHeight);
            });
    }

    [Fact]
    public async Task GetUserImageLegacy_IgnoresOtherProcessingParameters()
    {
        await RunLegacyEndpointAsync(
            originalWidth: 800,
            originalHeight: 700,
            async (controller, userId, capture) =>
            {
                await controller.GetUserImageLegacy(
                    userId,
                    ImageType.Primary,
                    tag: "abc",
                    format: ImageFormat.Png,
                    maxWidth: 200,
                    maxHeight: 180,
                    percentPlayed: 50,
                    unplayedCount: 3,
                    width: 600,
                    height: 500,
                    quality: 50,
                    fillWidth: 400,
                    fillHeight: 300,
                    blur: 2,
                    backgroundColor: "#000000",
                    foregroundLayer: "layer",
                    imageIndex: 1);

                var capturedOptions = capture.Options;
                Assert.NotNull(capturedOptions);
                Assert.Equal(200, capturedOptions.MaxWidth);
                Assert.Equal(180, capturedOptions.MaxHeight);
                Assert.Null(capturedOptions.Width);
                Assert.Null(capturedOptions.Height);
                Assert.Null(capturedOptions.FillWidth);
                Assert.Null(capturedOptions.FillHeight);
                Assert.Null(capturedOptions.Blur);
                Assert.Null(capturedOptions.UnplayedCount);
                Assert.Equal(0, capturedOptions.PercentPlayed);
                Assert.Null(capturedOptions.BackgroundColor);
                Assert.Null(capturedOptions.ForegroundLayer);
                Assert.Equal(90, capturedOptions.Quality);
                Assert.Equal(0, capturedOptions.ImageIndex);
            });
    }

    private static async Task RunLegacyEndpointAsync(
        int originalWidth,
        int originalHeight,
        Func<ImageController, Guid, OptionsCapture, Task> test)
    {
        var userId = Guid.NewGuid();
        var imagePath = Path.GetTempFileName();
        await File.WriteAllBytesAsync(imagePath, new byte[] { 0x89, 0x50, 0x4E, 0x47 }, TestContext.Current.CancellationToken);

        try
        {
            var user = new User(
                "test",
                typeof(DefaultAuthenticationProvider).FullName!,
                typeof(DefaultPasswordResetProvider).FullName!)
            {
                Id = userId,
                ProfileImage = new ImageInfo(imagePath)
            };

            var mockUserManager = new Mock<IUserManager>();
            mockUserManager.Setup(m => m.GetUserById(userId)).Returns(user);

            var capture = new OptionsCapture();
            var mockImageProcessor = new Mock<IImageProcessor>();
            mockImageProcessor
                .Setup(p => p.GetImageDimensions(It.Is<string>(path => path == imagePath)))
                .Returns(new ImageDimensions(originalWidth, originalHeight));
            mockImageProcessor
                .Setup(p => p.ProcessImage(It.IsAny<ImageProcessingOptions>()))
                .Callback<ImageProcessingOptions>(options => capture.Options = options)
                .ReturnsAsync((imagePath, "image/png", DateTime.UtcNow));

            var controller = new ImageController(
                mockUserManager.Object,
                new Mock<ILibraryManager>().Object,
                new Mock<IProviderManager>().Object,
                mockImageProcessor.Object,
                new Mock<IFileSystem>().Object,
                NullLogger<ImageController>.Instance,
                new Mock<IServerConfigurationManager>().Object,
                new Mock<IApplicationPaths>().Object,
                new Mock<ISchedulesDirectService>().Object)
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext()
                }
            };

            await test(controller, userId, capture);
        }
        finally
        {
            File.Delete(imagePath);
        }
    }

    private sealed class OptionsCapture
    {
        public ImageProcessingOptions? Options { get; set; }
    }
}
