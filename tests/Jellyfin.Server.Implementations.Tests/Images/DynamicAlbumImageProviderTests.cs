using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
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

public sealed class DynamicAlbumImageProviderTests
{
    [Theory]
    [InlineData(true, null)]
    [InlineData(false, false)]
    public async Task FetchToFileInternal_UsesLibraryImagePreferenceForMusicAlbum(bool musicAlbum, bool? saveWithMedia)
    {
        BaseItem item = musicAlbum ? new MusicAlbum() : new PhotoAlbum();
        var applicationPaths = new Mock<IApplicationPaths>();
        applicationPaths.SetupGet(x => x.TempDirectory).Returns(Path.GetTempPath());
        var providerManager = new Mock<IProviderManager>();
        var token = TestContext.Current.CancellationToken;
        providerManager.Setup(x => x.SaveImage(item, It.IsAny<string>(), "image/jpeg", ImageType.Primary, null, saveWithMedia, token))
            .Returns(Task.CompletedTask);

        var provider = new TestableImageProvider(applicationPaths.Object, providerManager.Object);
        await provider.FetchImage(item, token);

        providerManager.Verify(x => x.SaveImage(item, It.IsAny<string>(), "image/jpeg", ImageType.Primary, null, saveWithMedia, token), Times.Once);
    }

    private sealed class TestableImageProvider : BaseDynamicImageProvider<BaseItem>
    {
        public TestableImageProvider(IApplicationPaths applicationPaths, IProviderManager providerManager)
            : base(Mock.Of<IFileSystem>(), providerManager, applicationPaths, Mock.Of<IImageProcessor>())
        {
        }

        public Task FetchImage(BaseItem item, CancellationToken cancellationToken)
            => FetchToFileInternal(item, [item], ImageType.Primary, cancellationToken);

        protected override IReadOnlyList<BaseItem> GetItemsWithImages(BaseItem item) => [item];

        protected override string CreateImage(BaseItem item, IReadOnlyCollection<BaseItem> itemsWithImages, string outputPathWithoutExtension, ImageType imageType, int imageIndex)
            => Path.ChangeExtension(outputPathWithoutExtension, ".jpg");
    }
}
