using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Providers.MediaInfo;

namespace Jellyfin.Scanner.Enrichment.Probe;

/// <summary>
/// Takes the place of a provider that makes images from a media file, to give it the streams that were just probed. The
/// provider itself would look for them in the database, which does not have them until Stage 4.
/// </summary>
internal sealed class ScanImageExtractor : IDynamicImageProvider
{
    private readonly IStreamImageProvider _provider;
    private readonly MediaProbe _probe;

    /// <summary>
    /// Initializes a new instance of the <see cref="ScanImageExtractor"/> class.
    /// </summary>
    /// <param name="provider">The provider.</param>
    /// <param name="probe">The probe of the file.</param>
    public ScanImageExtractor(IStreamImageProvider provider, MediaProbe probe)
    {
        _provider = provider;
        _probe = probe;
    }

    /// <inheritdoc />
    public string Name => _provider.Name;

    /// <inheritdoc />
    public bool Supports(BaseItem item) => _provider.Supports(item);

    /// <inheritdoc />
    public IEnumerable<ImageType> GetSupportedImages(BaseItem item) => _provider.GetSupportedImages(item);

    /// <inheritdoc />
    public Task<DynamicImageResponse> GetImage(BaseItem item, ImageType type, CancellationToken cancellationToken)
        => _provider.GetImage(item, type, _probe.MediaStreams, _probe.Attachments, cancellationToken);
}
