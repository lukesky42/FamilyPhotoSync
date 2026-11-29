using Microsoft.EntityFrameworkCore;

namespace FamilyPhotoSync.Core.Data;

public sealed class FamilyPhotoSyncDbContext(DbContextOptions<FamilyPhotoSyncDbContext> options)
    : DbContext(options)
{
    public DbSet<SyncedAsset> SyncedAssets => Set<SyncedAsset>();

    public DbSet<AndroidDevice> AndroidDevices => Set<AndroidDevice>();

    public DbSet<StagingMapping> StagingMappings => Set<StagingMapping>();

    public DbSet<StagingLedgerEntry> StagingLedger => Set<StagingLedgerEntry>();

    public DbSet<IngestLogEntry> IngestLog => Set<IngestLogEntry>();

    public DbSet<AppSetting> AppSettings => Set<AppSetting>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SyncedAsset>(e =>
        {
            e.HasIndex(a => new { a.SourceLabel, a.Sha256Hash }).IsUnique();
            e.HasIndex(a => a.CapturedAtLocal);
            e.HasIndex(a => a.SyncedAtUtc);
            e.HasIndex(a => a.FullPath).IsUnique();
            e.Property(a => a.Sha256Hash).HasMaxLength(64);
            e.Property(a => a.SourceLabel).HasMaxLength(128);
            e.Property(a => a.OriginalFileName).HasMaxLength(255);
            e.Property(a => a.StoredFileName).HasMaxLength(255);
            e.Property(a => a.RelativePath).HasMaxLength(600);
            e.Property(a => a.FullPath).HasMaxLength(1024);
        });

        modelBuilder.Entity<AndroidDevice>(e =>
        {
            e.HasIndex(d => d.Name).IsUnique();
            e.Property(d => d.Name).HasMaxLength(128);
            e.Property(d => d.PlatformLabel).HasMaxLength(128);
            e.Property(d => d.TargetSubfolder).HasMaxLength(200);
            e.Property(d => d.TargetNasRoot).HasMaxLength(1024);
            e.Property(d => d.ScheduleFrequency).HasConversion<string>().HasMaxLength(16);
        });

        modelBuilder.Entity<StagingMapping>(e =>
        {
            e.HasIndex(m => m.Name).IsUnique();
            e.Property(m => m.Name).HasMaxLength(128);
            e.Property(m => m.SourceLocalPath).HasMaxLength(1024);
            e.Property(m => m.TargetNasRoot).HasMaxLength(1024);
            e.Property(m => m.TargetDeviceLabel).HasMaxLength(128);
            e.Property(m => m.TargetSubfolder).HasMaxLength(200);
            e.Property(m => m.PostIngestAction).HasConversion<string>().HasMaxLength(32);
        });

        modelBuilder.Entity<StagingLedgerEntry>(e =>
        {
            e.HasIndex(l => new { l.StagingMappingId, l.SourcePath, l.SizeBytes, l.LastWriteUtc })
                .IsUnique()
                .HasDatabaseName("IX_StagingLedger_Fingerprint");
            e.Property(l => l.SourcePath).HasMaxLength(1024);
            e.Property(l => l.Outcome).HasMaxLength(32);
        });

        modelBuilder.Entity<IngestLogEntry>(e =>
        {
            e.HasIndex(l => l.TimestampUtc);
            e.Property(l => l.Level).HasMaxLength(16);
            e.Property(l => l.Category).HasMaxLength(32);
            e.Property(l => l.Message).HasMaxLength(1024);
        });

        modelBuilder.Entity<AppSetting>(e =>
        {
            e.HasKey(s => s.Key);
            e.Property(s => s.Key).HasMaxLength(128);
        });
    }
}
