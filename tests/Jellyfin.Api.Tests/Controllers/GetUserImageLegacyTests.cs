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
    public async Task GetUserImageLegacy_ForwardsImageSizingParametersToImageProcessor()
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

            ImageProcessingOptions? capturedOptions = null;
            var mockImageProcessor = new Mock<IImageProcessor>();
            mockImageProcessor
                .Setup(p => p.ProcessImage(It.IsAny<ImageProcessingOptions>()))
                .Callback<ImageProcessingOptions>(options => capturedOptions = options)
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

            await controller.GetUserImageLegacy(
                userId,
                ImageType.Primary,
                tag: "abc",
                format: ImageFormat.Png,
                maxWidth: 800,
                maxHeight: 700,
                percentPlayed: null,
                unplayedCount: null,
                width: 600,
                height: 500,
                quality: 85,
                fillWidth: 400,
                fillHeight: 300,
                blur: 2,
                backgroundColor: "#000000",
                foregroundLayer: null,
                imageIndex: 0);

            Assert.NotNull(capturedOptions);
            Assert.Equal(600, capturedOptions.Width);
            Assert.Equal(500, capturedOptions.Height);
            Assert.Equal(800, capturedOptions.MaxWidth);
            Assert.Equal(700, capturedOptions.MaxHeight);
            Assert.Equal(85, capturedOptions.Quality);
            Assert.Equal(400, capturedOptions.FillWidth);
            Assert.Equal(300, capturedOptions.FillHeight);
            Assert.Equal(2, capturedOptions.Blur);
            Assert.Equal("#000000", capturedOptions.BackgroundColor);
        }
        finally
        {
            File.Delete(imagePath);
        }
    }
}
