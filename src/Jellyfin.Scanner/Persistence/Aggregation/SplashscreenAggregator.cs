using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Scanning;
using MediaBrowser.Controller.Scanning.Model;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Scanner.Persistence.Aggregation;

/// <summary>
/// Draws a new splash screen when images changed during the scan.
/// </summary>
internal sealed class SplashscreenAggregator : IScanAggregator
{
    private readonly IItemRepository _itemRepository;
    private readonly IImageEncoder _imageEncoder;

    /// <summary>
    /// Initializes a new instance of the <see cref="SplashscreenAggregator"/> class.
    /// </summary>
    /// <param name="itemRepository">The item repository.</param>
    /// <param name="imageEncoder">The image encoder.</param>
    public SplashscreenAggregator(IItemRepository itemRepository, IImageEncoder imageEncoder)
    {
        _itemRepository = itemRepository;
        _imageEncoder = imageEncoder;
    }

    /// <inheritdoc />
    public string Name => "Splash screen";

    /// <inheritdoc />
    public int Order => 20;

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PersistenceOperation>> AggregateSubtreeAsync(PersistencePlan plan, ScanRequest request, CancellationToken cancellationToken)
        => ValueTask.FromResult<IReadOnlyList<PersistenceOperation>>([]);

    /// <inheritdoc />
    public ValueTask<PersistencePlan?> CompleteScanAsync(ScanResult result, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (result.ImagesChanged)
        {
            // Thumbs fit better, because the title is in them, but TMDb does not have them.
            var backdrops = GetImagePaths(ImageType.Thumb);
            _imageEncoder.CreateSplashscreen(GetImagePaths(ImageType.Primary), backdrops.Count > 0 ? backdrops : GetImagePaths(ImageType.Backdrop));
        }

        return ValueTask.FromResult<PersistencePlan?>(null);
    }

    private List<string> GetImagePaths(ImageType type)
        => _itemRepository
            .GetItemList(new InternalItemsQuery
            {
                CollapseBoxSetItems = false,
                Recursive = true,
                DtoOptions = new DtoOptions(false),
                ImageTypes = [type],
                Limit = 30,
                MaxParentalRating = new(13, null),
                OrderBy = [(ItemSortBy.Random, SortOrder.Ascending)],
                IncludeItemTypes = [BaseItemKind.Movie, BaseItemKind.Series]
            })
            .Select(i => i.GetImages(type).FirstOrDefault()?.Path)
            .Where(p => !string.IsNullOrEmpty(p))
            .Select(p => p!)
            .ToList();
}
