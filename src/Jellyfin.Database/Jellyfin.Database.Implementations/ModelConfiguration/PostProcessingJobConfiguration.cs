using Jellyfin.Database.Implementations.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Jellyfin.Database.Implementations.ModelConfiguration;

/// <summary>
/// Configuration of the post-processing jobs.
/// </summary>
public class PostProcessingJobConfiguration : IEntityTypeConfiguration<PostProcessingJobEntity>
{
    /// <inheritdoc/>
    public void Configure(EntityTypeBuilder<PostProcessingJobEntity> builder)
    {
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.JobType).HasMaxLength(128);
        builder.HasOne(e => e.Item).WithMany().HasForeignKey(e => e.ItemId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(e => new { e.ItemId, e.JobType }).IsUnique();

        // The order in which jobs run, without those that were given up. So the first one that fits is the next one.
        builder.HasIndex(e => new { e.Priority, e.DateCreated })
            .IsDescending(true, false)
            .HasFilter("\"State\" <> 4");
    }
}
