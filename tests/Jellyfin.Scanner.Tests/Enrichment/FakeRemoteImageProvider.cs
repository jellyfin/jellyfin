using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Providers;

namespace Jellyfin.Scanner.Tests.Enrichment;

/// <summary>
/// Offers online images.
/// </summary>
/// <param name="types">The types of the images.</param>
internal sealed class FakeRemoteImageProvider(params ImageType[] types) : IRemoteImageProvider
{
    public string Name => "Remote images";

    public int Calls { get; private set; }

    public bool Supports(BaseItem item) => true;

    public IEnumerable<ImageType> GetSupportedImages(BaseItem item) => types;

    public Task<IEnumerable<RemoteImageInfo>> GetImages(BaseItem item, CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult(types.Select(t => new RemoteImageInfo { ProviderName = Name, Type = t, Url = $"https://images.example/{t}.jpg", Width = 2000, Height = 3000 }));
    }

    public Task<HttpResponseMessage> GetImageResponse(string url, CancellationToken cancellationToken)
        => Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(Encoding.UTF8.GetBytes("remote " + url)) { Headers = { { "Content-Type", "image/jpeg" } } } });
}
