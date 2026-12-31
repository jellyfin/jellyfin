using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Scanner.Tests.Enrichment;

/// <summary>
/// Makes an image, for example from the video.
/// </summary>
/// <param name="type">The type of the image.</param>
internal sealed class FakeDynamicImageProvider(ImageType type) : IDynamicImageProvider
{
    public string Name => "Dynamic images";

    public int Calls { get; private set; }

    public bool Supports(BaseItem item) => true;

    public IEnumerable<ImageType> GetSupportedImages(BaseItem item) => [type];

    public Task<DynamicImageResponse> GetImage(BaseItem item, ImageType type, CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult(new DynamicImageResponse
        {
            HasImage = true,
            Format = ImageFormat.Jpg,
            Stream = new MemoryStream("dynamic"u8.ToArray())
        });
    }
}
