using System;
using System.IO;
using System.Threading.Tasks;
using Emby.Photos;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Jellyfin.Providers.Tests.Photos;

[Collection<PhotoProviderCollection>]
public class PhotoProviderTests
{
    private const string TaggedFileName = "01 - Filename title";
    private const string UntaggedFileName = "02 - Untagged";
    private const string EmbeddedTitle = "Embedded title";
    private const string EditedTitle = "Edited title";

    [Theory]
    [InlineData(TaggedFileName, null, false, false, TaggedFileName, TaggedFileName)]
    [InlineData(TaggedFileName, true, false, false, TaggedFileName, EmbeddedTitle)]
    [InlineData(TaggedFileName, true, false, false, EditedTitle, EmbeddedTitle)]
    [InlineData(TaggedFileName, true, false, true, EditedTitle, EditedTitle)]
    [InlineData(TaggedFileName, false, false, false, EditedTitle, EditedTitle)]
    [InlineData(TaggedFileName, false, false, false, EmbeddedTitle, EmbeddedTitle)]
    [InlineData(TaggedFileName, false, true, false, EmbeddedTitle, TaggedFileName)]
    [InlineData(TaggedFileName, false, true, true, EmbeddedTitle, EmbeddedTitle)]
    [InlineData(TaggedFileName, false, true, false, EditedTitle, EditedTitle)]
    [InlineData(UntaggedFileName, false, true, false, EditedTitle, EditedTitle)]
    [InlineData(UntaggedFileName, true, true, false, UntaggedFileName, UntaggedFileName)]
    public async Task FetchAsync_RespectsTitlePreferenceAndPreservesLockedNames(
        string fileName,
        bool? preferEmbeddedTitles,
        bool replaceAllMetadata,
        bool lockName,
        string currentName,
        string expectedName)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Test Data", "Images", fileName + ".jpg");
        var item = new Photo
        {
            Path = path,
            Name = currentName,
            LockedFields = lockName ? [MetadataField.Name] : []
        };

        var libraryOptions = preferEmbeddedTitles.HasValue
            ? new LibraryOptions { EnableEmbeddedTitles = preferEmbeddedTitles.Value }
            : new LibraryOptions();
        var libraryManager = new Mock<ILibraryManager>();
        libraryManager.Setup(l => l.GetLibraryOptions(item)).Returns(libraryOptions);

        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(f => f.GetFileInfo(path)).Returns(new FileSystemMetadata { FullName = path });
        var previousFileSystem = BaseItem.FileSystem;
        BaseItem.FileSystem = fileSystem.Object;

        try
        {
            var provider = new PhotoProvider(NullLogger<PhotoProvider>.Instance, Mock.Of<IImageProcessor>(), libraryManager.Object);
            var options = new MetadataRefreshOptions(Mock.Of<IDirectoryService>())
            {
                MetadataRefreshMode = replaceAllMetadata ? MetadataRefreshMode.FullRefresh : MetadataRefreshMode.Default,
                ReplaceAllMetadata = replaceAllMetadata
            };
            await provider.FetchAsync(item, options, TestContext.Current.CancellationToken);

            Assert.Equal(expectedName, item.Name);
            Assert.Equal(64, item.Width);
            Assert.Equal(64, item.Height);
        }
        finally
        {
            BaseItem.FileSystem = previousFileSystem;
        }
    }
}
