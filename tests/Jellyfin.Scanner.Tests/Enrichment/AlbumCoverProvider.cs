using System.Collections.Generic;
using Emby.Server.Implementations.Images;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;

namespace Jellyfin.Scanner.Tests.Enrichment;

/// <summary>
/// Shows which items the image of an album is taken from.
/// </summary>
/// <param name="fileSystem">The file system.</param>
/// <param name="providerManager">The provider manager.</param>
/// <param name="paths">The application paths.</param>
/// <param name="images">The image processor.</param>
/// <param name="libraryManager">The library manager.</param>
internal sealed class AlbumCoverProvider(IFileSystem fileSystem, IProviderManager providerManager, IApplicationPaths paths, IImageProcessor images, ILibraryManager libraryManager)
    : MusicAlbumImageProvider(fileSystem, providerManager, paths, images, libraryManager)
{
    public IReadOnlyList<BaseItem> GetSources(BaseItem album) => GetItemsWithImages(album);
}
