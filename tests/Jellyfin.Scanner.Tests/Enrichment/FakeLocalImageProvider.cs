using System;
using System.Collections.Generic;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;

namespace Jellyfin.Scanner.Tests.Enrichment;

/// <summary>
/// Finds images next to the file.
/// </summary>
/// <param name="getImages">Returns the images.</param>
internal sealed class FakeLocalImageProvider(Func<BaseItem, IEnumerable<LocalImageInfo>> getImages) : ILocalImageProvider
{
    public string Name => "Local images";

    public bool Supports(BaseItem item) => true;

    public IEnumerable<LocalImageInfo> GetImages(BaseItem item, IDirectoryService directoryService) => getImages(item);
}
