using System;
using System.Linq;
using Jellyfin.Scanner.Tests.Aggregation;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Moq;
using Xunit;

namespace Jellyfin.Scanner.Tests.Enrichment;

/// <summary>
/// An album takes its image from its songs, also from those that are not stored yet.
/// </summary>
public class AlbumCoverTests
{
    [Theory]
    [InlineData(true, "Stored")]
    [InlineData(false, "B")]
    public void Album_StoredSongsFirst(bool hasStoredSong, string expected)
    {
        var library = new InMemoryLibraryManager();
        library.Mock.Setup(m => m.GetItemList(It.IsAny<InternalItemsQuery>())).Returns(hasStoredSong ? [Create("Stored", true)] : []);
        var album = new MusicAlbum { Children = [Create("C", true), Create("A", false), Create("B", true)] };
        var provider = new AlbumCoverProvider(Mock.Of<IFileSystem>(), Mock.Of<IProviderManager>(), Mock.Of<IApplicationPaths>(), Mock.Of<IImageProcessor>(), library.Object);

        Assert.Equal([expected], provider.GetSources(album).Select(i => i.Name));
    }

    private static Audio Create(string name, bool hasImage)
        => new() { Name = name, SortName = name, ImageInfos = hasImage ? [new ItemImageInfo { Path = name, Type = ImageType.Primary }] : [] };
}
