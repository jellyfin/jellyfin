using System;
using System.Collections.Generic;
using System.IO;
using Emby.Server.Implementations.Images;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Images;

public sealed class GenreImageProviderTests
{
    [Theory]
    [InlineData(false, 400, 600)]
    [InlineData(true, 600, 600)]
    public void CreateImage_GenrePrimary_UsesExpectedAspectRatio(bool music, int width, int height)
    {
        BaseItem genre = music ? new MusicGenre { Name = "Rock" } : new Genre { Name = "Action" };
        var imageProcessor = new Mock<IImageProcessor>();
        imageProcessor.SetupGet(x => x.SupportsImageCollageCreation).Returns(true);
        var provider = new TestableDynamicImageProvider(imageProcessor.Object);

        var image = provider.CreatePrimaryImage(genre, Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));

        Assert.NotNull(image);
        imageProcessor.Verify(
            x => x.CreateImageCollage(
                It.Is<ImageCollageOptions>(options => options.Width == width && options.Height == height),
                genre.Name),
            Times.Once);
    }

    private sealed class TestableDynamicImageProvider : BaseDynamicImageProvider<BaseItem>
    {
        public TestableDynamicImageProvider(IImageProcessor imageProcessor)
            : base(Mock.Of<IFileSystem>(), Mock.Of<IProviderManager>(), Mock.Of<IApplicationPaths>(), imageProcessor)
        {
        }

        public string CreatePrimaryImage(BaseItem item, string outputPath)
            => CreateImage(item, [item], outputPath, ImageType.Primary, 0);

        protected override IReadOnlyList<BaseItem> GetItemsWithImages(BaseItem item) => [item];

        protected override IEnumerable<string> GetStripCollageImagePaths(BaseItem item, IEnumerable<BaseItem> items)
            => ["poster.jpg"];
    }
}
