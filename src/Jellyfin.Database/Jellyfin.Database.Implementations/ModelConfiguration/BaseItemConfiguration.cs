using System;
using Jellyfin.Database.Implementations.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Jellyfin.Database.Implementations.ModelConfiguration;

/// <summary>
/// Configuration for BaseItem.
/// </summary>
public class BaseItemConfiguration : IEntityTypeConfiguration<BaseItemEntity>
{
    /// <inheritdoc/>
    public void Configure(EntityTypeBuilder<BaseItemEntity> builder)
    {
        builder.HasKey(e => e.Id);
        // TODO: See rant in entity file.
        // builder.HasOne(e => e.Parent).WithMany(e => e.DirectChildren).HasForeignKey(e => e.ParentId);
        // builder.HasOne(e => e.TopParent).WithMany(e => e.AllChildren).HasForeignKey(e => e.TopParentId);
        // builder.HasOne(e => e.Season).WithMany(e => e.SeasonEpisodes).HasForeignKey(e => e.SeasonId);
        // builder.HasOne(e => e.Series).WithMany(e => e.SeriesEpisodes).HasForeignKey(e => e.SeriesId);
        builder.HasMany(e => e.Peoples);
        builder.HasMany(e => e.UserData);
        builder.HasMany(e => e.ItemValues);
        builder.HasMany(e => e.MediaStreams);
        builder.HasMany(e => e.Chapters);
        builder.HasMany(e => e.Provider);
        builder.HasMany(e => e.Parents);
        builder.HasMany(e => e.Children);
        builder.HasMany(e => e.DirectChildren).WithOne(e => e.DirectParent).HasForeignKey(e => e.ParentId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(e => e.Extras).WithOne(e => e.Owner).HasForeignKey(e => e.OwnerId).OnDelete(DeleteBehavior.NoAction);
        builder.HasMany(e => e.LockedFields);
        builder.HasMany(e => e.TrailerTypes);
        builder.HasMany(e => e.Images);

        builder.HasIndex(e => e.Path);
        builder.HasIndex(e => e.ParentId);
        builder.HasIndex(e => e.OwnerId)
            .HasFilter("\"OwnerId\" IS NOT NULL");
        builder.HasIndex(e => e.Name);
        builder.HasIndex(e => new { e.ExtraType, e.OwnerId })
            .HasFilter("\"ExtraType\" IS NOT NULL");
        builder.HasIndex(e => e.PresentationUniqueKey);
        // covering index
        builder.HasIndex(e => new { e.TopParentId, e.Id });
        // series
        builder.HasIndex(e => new { e.Type, e.SeriesPresentationUniqueKey, e.PresentationUniqueKey, e.SortName });
        // series counts
        // seriesdateplayed sort order
        builder.HasIndex(e => new { e.Type, e.SeriesPresentationUniqueKey, e.IsFolder, e.IsVirtualItem });
        // live tv programs
        builder.HasIndex(e => new { e.Type, e.TopParentId, e.StartDate });
        // covering index for getitemvalues
        builder.HasIndex(e => new { e.Type, e.TopParentId, e.Id });
        // used by movie suggestions and PresentationUniqueKey grouping; also carries the columns of the
        // owner/extra/primary-version predicates and Id so grouping queries are index-only
        // count PresentationUniqueKey with Select(PresentationUniqueKey).Distinct().Count(), not a
        // PresentationUniqueKey IS NOT NULL filter: with this index the filter makes SQLite walk
        // IX_BaseItems_PresentationUniqueKey with a table lookup per row (3-6x slower)
        builder.HasIndex(e => new { e.Type, e.TopParentId, e.PresentationUniqueKey, e.OwnerId, e.ExtraType, e.PrimaryVersionId, e.Id });
        // latest items
        builder.HasIndex(e => new { e.Type, e.TopParentId, e.IsVirtualItem, e.PresentationUniqueKey, e.DateCreated });
        builder.HasIndex(e => new { e.IsFolder, e.TopParentId, e.IsVirtualItem, e.PresentationUniqueKey, e.DateCreated });
        // latest items - optimized for sorting by DateCreated (no PresentationUniqueKey breaking the sort)
        builder.HasIndex(e => new { e.TopParentId, e.Type, e.IsVirtualItem, e.DateCreated });
        builder.HasIndex(e => new { e.TopParentId, e.IsFolder, e.IsVirtualItem, e.DateCreated });
        builder.HasIndex(e => new { e.TopParentId, e.MediaType, e.IsVirtualItem, e.DateCreated });
        // resume
        builder.HasIndex(e => new { e.MediaType, e.TopParentId, e.IsVirtualItem, e.PresentationUniqueKey });
        // alternate versions of an item, e.g. resolving the played date of a version onto its primary.
        // Filtered: almost no item has a primary version, and an index covering those rows too would tempt
        // the planner into serving "PrimaryVersionId IS NULL" - true for the whole library - out of it.
        builder.HasIndex(e => e.PrimaryVersionId)
            .HasFilter("\"PrimaryVersionId\" IS NOT NULL");
        // sorted library queries (e.g., Series sorted by SortName)
        builder.HasIndex(e => new { e.Type, e.TopParentId, e.SortName });
        // NextUp: per-series episode ordering (index seek + range scan on season/episode)
        builder.HasIndex(e => new { e.Type, e.SeriesPresentationUniqueKey, e.ParentIndexNumber, e.IndexNumber });
        // ByName queries: WHERE Type = X AND CleanName IN (...)
        builder.HasIndex(e => new { e.Type, e.CleanName });
        // Latest TV: GROUP BY SeriesName
        builder.HasIndex(e => e.SeriesName);
        // Latest TV: episode count per season, season count per series
        builder.HasIndex(e => e.SeasonId);
        builder.HasIndex(e => e.SeriesId);

        // Items/Counts: SELECT Type, COUNT(*) GROUP BY Type filtered by TopParentId.
        builder.HasIndex(e => new { e.TopParentId, e.Type, e.IsVirtualItem })
            .HasFilter("\"PrimaryVersionId\" IS NULL AND (\"OwnerId\" IS NULL OR \"ExtraType\" IS NOT NULL)");

        builder.HasData(new BaseItemEntity()
        {
            Id = Guid.Parse("00000000-0000-0000-0000-000000000001"),
            Type = "PLACEHOLDER",
            Name = "This is a placeholder item for UserData that has been detached from its original item",
        });
    }
}
