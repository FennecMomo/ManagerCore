using ManagerCore.Server.Feedback;
using ManagerCore.Server.Accounts;
using ManagerCore.Server.Distribution;
using ManagerCore.Server.Software;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace ManagerCore.Server.Platform;

public sealed class PlatformDbContext(DbContextOptions<PlatformDbContext> options) : IdentityDbContext<IdentityUser>(options)
{
    public DbSet<SoftwareRelease> Releases => Set<SoftwareRelease>();
    public DbSet<SoftwareDelta> Deltas => Set<SoftwareDelta>();
    public DbSet<SoftwareRecord> Software => Set<SoftwareRecord>();
    public DbSet<FeedbackRecord> Feedback => Set<FeedbackRecord>();
    public DbSet<FeedbackAttachment> Attachments => Set<FeedbackAttachment>();
    public DbSet<DeveloperProfile> DeveloperProfiles => Set<DeveloperProfile>();
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.Entity<DeveloperProfile>().HasKey(x => x.OwnerId);
        builder.Entity<DeveloperProfile>().HasOne<IdentityUser>().WithOne().HasForeignKey<DeveloperProfile>(x => x.OwnerId).OnDelete(DeleteBehavior.Cascade);
        builder.Entity<SoftwareRelease>().HasOne(x => x.Software).WithMany().HasForeignKey(x => x.SoftwareId).OnDelete(DeleteBehavior.Restrict);
        builder.Entity<SoftwareRelease>().HasIndex(x => new { x.SoftwareId, x.Version }).IsUnique();
        builder.Entity<SoftwareRelease>().Property(x => x.PublishedUtc).HasConversion(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
        builder.Entity<SoftwareDelta>().HasOne(x => x.Software).WithMany().HasForeignKey(x => x.SoftwareId).OnDelete(DeleteBehavior.Restrict);
        builder.Entity<SoftwareDelta>().HasOne(x => x.FromRelease).WithMany().HasForeignKey(x => x.FromReleaseId).OnDelete(DeleteBehavior.Restrict);
        builder.Entity<SoftwareDelta>().HasOne(x => x.ToRelease).WithMany().HasForeignKey(x => x.ToReleaseId).OnDelete(DeleteBehavior.Restrict);
        builder.Entity<SoftwareDelta>().HasIndex(x => new { x.FromReleaseId, x.ToReleaseId }).IsUnique();
        builder.Entity<SoftwareDelta>().HasIndex(x => new { x.Status, x.CreatedUtc });
        builder.Entity<SoftwareDelta>().Property(x => x.CreatedUtc).HasConversion(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
        builder.Entity<SoftwareDelta>().Property(x => x.UpdatedUtc).HasConversion(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
        builder.Entity<SoftwareDelta>().Property(x => x.StartedUtc).HasConversion(value => value, value => value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : (DateTime?)null);
        builder.Entity<SoftwareDelta>().Property(x => x.CompletedUtc).HasConversion(value => value, value => value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : (DateTime?)null);
        builder.Entity<SoftwareRecord>().HasOne<IdentityUser>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
        builder.Entity<SoftwareRecord>().HasIndex(x => x.OwnerId);
        builder.Entity<SoftwareRecord>().HasIndex(x => new { x.OwnerId, x.SoftwareKey }).IsUnique();
        builder.Entity<FeedbackRecord>().HasOne(x => x.Software).WithMany().HasForeignKey(x => x.SoftwareId).OnDelete(DeleteBehavior.Restrict);
        builder.Entity<FeedbackRecord>().HasIndex(x => new { x.SoftwareId, x.SubmissionId }).IsUnique();
        builder.Entity<FeedbackRecord>().HasIndex(x => new { x.SoftwareId, x.Status, x.UpdatedUtc });
        builder.Entity<FeedbackRecord>().Property(x => x.Status).HasConversion<string>();
        builder.Entity<FeedbackRecord>().Property(x => x.Category).HasConversion<string>();
        builder.Entity<FeedbackRecord>().Property(x => x.Revision).IsConcurrencyToken();
        builder.Entity<FeedbackAttachment>().HasOne(x => x.Feedback).WithMany(x => x.Attachments).HasForeignKey(x => x.FeedbackId);
        // SQLite stores DateTime ticks without Kind. Keep the UTC wire contract after reload.
        builder.Entity<SoftwareRecord>().Property(x => x.CreatedUtc).HasConversion(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
        builder.Entity<SoftwareRecord>().Property(x => x.UpdatedUtc).HasConversion(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
        builder.Entity<FeedbackRecord>().Property(x => x.CreatedUtc).HasConversion(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
        builder.Entity<FeedbackRecord>().Property(x => x.UpdatedUtc).HasConversion(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
    }
}
