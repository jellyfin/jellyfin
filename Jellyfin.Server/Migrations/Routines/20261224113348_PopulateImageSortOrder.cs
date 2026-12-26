using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Server.ServerSetupApp;
using MediaBrowser.Controller.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Server.Migrations.Routines;

/// <summary>
/// Populates SortOrder for backdrop images using filename-based priority and numeric ordering.
/// </summary>
[JellyfinMigration("2026-12-24T11:33:48", nameof(PopulateImageSortOrder))]
[JellyfinMigrationBackup(JellyfinDb = true)]
public class PopulateImageSortOrder : IAsyncMigrationRoutine
{
    private const int PageSize = 5000;

    private readonly IStartupLogger<PopulateImageSortOrder> _logger;
    private readonly IDbContextFactory<JellyfinDbContext> _dbProvider;

    /// <summary>
    /// Initializes a new instance of the <see cref="PopulateImageSortOrder"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="dbProvider">The database context factory.</param>
    public PopulateImageSortOrder(
        IStartupLogger<PopulateImageSortOrder> logger,
        IDbContextFactory<JellyfinDbContext> dbProvider)
    {
        _logger = logger;
        _dbProvider = dbProvider;
    }

    /// <inheritdoc/>
    public async Task PerformAsync(CancellationToken cancellationToken)
    {
        var context = await _dbProvider.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (context.ConfigureAwait(false))
        {
            var itemsWithBackdrops = context.BaseItems
                .Where(b => b.Images!.Any(i => i.ImageType == ImageInfoImageType.Backdrop));

            var records = await itemsWithBackdrops.CountAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Populating SortOrder for backdrops of {Count} items", records);

            var sw = Stopwatch.StartNew();
            int totalUpdated = 0;
            int processedInPartition = 0;

            await foreach (var item in itemsWithBackdrops
                .Select(b => new
                {
                    b.Id,
                    b.Path,
                    Backdrops = b.Images!.Where(i => i.ImageType == ImageInfoImageType.Backdrop).ToList()
                })
                .OrderBy(b => b.Id)
                .WithPartitionProgress((partition) => _logger.LogInformation("Processed: {Offset}/{Total} - Updated: {UpdatedCount} - Time: {Elapsed}", partition * PageSize, records, totalUpdated, sw.Elapsed))
                .PartitionEagerAsync(PageSize, cancellationToken)
                .WithCancellation(cancellationToken)
                .ConfigureAwait(false))
            {
                totalUpdated += AssignSortOrder(item.Backdrops, item.Path);
                processedInPartition++;

                if (processedInPartition >= PageSize)
                {
                    await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                    // Clear tracked entities to avoid memory growth across partitions
                    context.ChangeTracker.Clear();
                    processedInPartition = 0;
                }
            }

            // Partitioning stops silently on cancellation, don't let the migration be recorded as completed.
            cancellationToken.ThrowIfCancellationRequested();
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            _logger.LogInformation(
                "Populated SortOrder for {UpdatedCount} backdrops across {TotalCount} items in {Time}",
                totalUpdated,
                records,
                sw.Elapsed);
        }
    }

    private static int AssignSortOrder(List<BaseItemImageInfo> backdrops, string? itemPath)
    {
        var mediaFileName = Path.GetFileNameWithoutExtension(itemPath);
        var sorted = backdrops
            .OrderBy(i => ImageOrderingUtilities.GetImageOrderPriority(i.Path, mediaFileName))
            .ThenBy(i => ImageOrderingUtilities.GetNumericImageIndex(i.Path))
            .ThenBy(i => i.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        int updated = 0;
        for (int i = 0; i < sorted.Count; i++)
        {
            if (sorted[i].SortOrder != i)
            {
                sorted[i].SortOrder = i;
                updated++;
            }
        }

        return updated;
    }
}
