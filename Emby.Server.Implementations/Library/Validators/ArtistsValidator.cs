using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using Microsoft.Extensions.Logging;

namespace Emby.Server.Implementations.Library.Validators;

/// <summary>
/// Class ArtistsValidator.
/// </summary>
public class ArtistsValidator
{
    /// <summary>
    /// The library manager.
    /// </summary>
    private readonly ILibraryManager _libraryManager;

    /// <summary>
    /// The logger.
    /// </summary>
    private readonly ILogger<ArtistsValidator> _logger;
    private readonly IItemRepository _itemRepo;

    /// <summary>
    /// Initializes a new instance of the <see cref="ArtistsValidator" /> class.
    /// </summary>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="itemRepo">The item repository.</param>
    public ArtistsValidator(ILibraryManager libraryManager, ILogger<ArtistsValidator> logger, IItemRepository itemRepo)
    {
        _libraryManager = libraryManager;
        _logger = logger;
        _itemRepo = itemRepo;
    }

    /// <summary>
    /// Runs the specified progress.
    /// </summary>
    /// <param name="progress">The progress.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Task.</returns>
    public async Task Run(IProgress<double> progress, CancellationToken cancellationToken)
    {
        // First, so an artist whose folder went with its library is replaced by another of its name
        // before anything asks who is still credited.
        LinkUnlinkedCredits(cancellationToken);

        var names = _itemRepo.GetAllArtistNames();
        var existingArtistIds = _libraryManager.GetItemIds(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.MusicArtist]
        }).ToHashSet();

        var existingArtists = _libraryManager.GetArtists(names);

        var numComplete = 0;
        var count = names.Count;
        var refreshed = 0;

        foreach (var name in names)
        {
            try
            {
                MusicArtist? item = null;
                if (existingArtists.TryGetValue(name, out var artists) && artists.Length > 0)
                {
                    item = artists.OrderBy(i => i.IsAccessedByName ? 1 : 0).First();
                }

                // Fall back to GetArtist if not found (creates new item if needed)
                item ??= _libraryManager.GetArtist(name);

                if (item is not null)
                {
                    var isNew = !existingArtistIds.Contains(item.Id);
                    var neverRefreshed = item.DateLastRefreshed == default;

                    if (isNew || neverRefreshed)
                    {
                        await item.RefreshMetadata(cancellationToken).ConfigureAwait(false);
                        refreshed++;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error refreshing {ArtistName}", name);
            }

            numComplete++;
            double percent = numComplete;
            percent /= count;
            percent *= 100;

            progress.Report(percent);
        }

        _logger.LogInformation("Refreshed metadata for {RefreshedCount} new artists out of {TotalCount} total", refreshed, count);

        // Keyed on the credits rather than on the names above: two artists can share a name, and
        // the one a name lookup does not return is still credited.
        var deadEntities = _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [BaseItemKind.MusicArtist],
            IsDeadArtist = true,
            IsLocked = false
        }).OfType<MusicArtist>()
        .Where(item => item.IsAccessedByName)
        .ToList();

        foreach (var item in deadEntities)
        {
            _logger.LogInformation("Deleting dead {ItemType} {ItemId} {ItemName}", item.GetType().Name, item.Id.ToString("N", CultureInfo.InvariantCulture), item.Name);
        }

        _libraryManager.DeleteItemsUnsafeFast(deadEntities, deleteSourceFiles: true);

        progress.Report(100);
    }

    private void LinkUnlinkedCredits(CancellationToken cancellationToken)
    {
        foreach (var credit in _libraryManager.GetUnlinkedCredits())
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (credit.Type is not (PersonKind.Artist or PersonKind.AlbumArtist))
            {
                continue;
            }

            try
            {
                if (_libraryManager.GetOrCreateCreditItem(credit.Name, credit.Type) is { } artist)
                {
                    _libraryManager.LinkCreditsToItem(credit.Name, credit.Type, artist.Id);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error linking {Kind} credit {Name}", credit.Type, credit.Name);
            }
        }
    }
}
