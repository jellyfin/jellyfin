using Jellyfin.Database.Implementations.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Jellyfin.Database.Implementations.ModelConfiguration;

/// <summary>
/// MediaSegment configuration.
/// </summary>
public class MediaSegmentConfiguration : IEntityTypeConfiguration<MediaSegment>
{
    /// <inheritdoc/>
    public void Configure(EntityTypeBuilder<MediaSegment> builder)
    {
        builder.HasIndex(e => new { e.ItemId, e.Type });
    }
}
