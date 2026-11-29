using System.Security.Cryptography;
using System.Text;
using FamilyPhotoSync.Core.Data;
using FamilyPhotoSync.Core.Options;
using FamilyPhotoSync.Core.Services;
using FamilyPhotoSync.Core.Smb;
using FamilyPhotoSync.Core.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FamilyPhotoSync.Tests;

public sealed class StagingDeleteOnlyTests
{
    [Fact]
    public async Task Delete_only_removes_archived_sources_past_the_keep_window_without_uploading()
    {
        var root = Path.Combine(Path.GetTempPath(), $"fps-delete-only-{Guid.NewGuid():N}");
        var source = Path.Combine(root, "source");
        var archive = Path.Combine(root, "archive");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(archive);

        var archivedFile = Path.Combine(source, "archived.jpg");
        var pendingFile = Path.Combine(source, "pending.jpg");
        const string archivedContent = "already archived bytes";
        await File.WriteAllTextAsync(archivedFile, archivedContent);
        await File.WriteAllTextAsync(pendingFile, "never archived bytes");

        var clock = new MutableTimeProvider(new DateTimeOffset(2025, 2, 1, 12, 0, 0, TimeSpan.Zero));
        File.SetLastWriteTimeUtc(archivedFile, clock.GetUtcNow().UtcDateTime.AddDays(-40));
        File.SetLastWriteTimeUtc(pendingFile, clock.GetUtcNow().UtcDateTime.AddDays(-40));

        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        using var provider = BuildProvider(connection, clock);
        try
        {
            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();
                await db.Database.MigrateAsync();

                db.StagingMappings.Add(new StagingMapping
                {
                    Name = "Delete only",
                    SourceLocalPath = source,
                    TargetNasRoot = archive,
                    TargetDeviceLabel = "Camera",
                    SourceKeepDays = 30,
                    PostIngestAction = PostIngestAction.DeleteSource,
                    CreatedUtc = clock.GetUtcNow().UtcDateTime
                });

                db.SyncedAssets.Add(new SyncedAsset
                {
                    Sha256Hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(archivedContent))),
                    SourceLabel = "Camera",
                    OriginalFileName = "archived.jpg",
                    StoredFileName = "archived.jpg",
                    RelativePath = "2025/01/archived.jpg",
                    FullPath = Path.Combine(archive, "2025", "01", "archived.jpg"),
                    SizeBytes = archivedContent.Length,
                    MediaKind = MediaKind.Photo,
                    CapturedAtLocal = new DateTime(2025, 1, 15),
                    CaptureDateSource = CaptureDateSource.Exif,
                    Origin = IngestOrigin.StagingIngest,
                    SyncedAtUtc = clock.GetUtcNow().UtcDateTime
                });

                await db.SaveChangesAsync();
            }

            var runner = CreateRunner(provider, clock);
            var summary = await runner.DeleteOnlyAsync(1);

            Assert.Null(summary.Error);
            Assert.Equal(2, summary.Candidates);
            Assert.Equal(1, summary.Deleted);
            Assert.Equal(0, summary.Failed);
            Assert.False(File.Exists(archivedFile));
            Assert.True(File.Exists(pendingFile));

            await using var verifyScope = provider.CreateAsyncScope();
            var verifyDb = verifyScope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();
            Assert.Equal(1, await verifyDb.SyncedAssets.CountAsync());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Delete_only_does_nothing_while_the_mapping_keeps_its_sources()
    {
        var root = Path.Combine(Path.GetTempPath(), $"fps-delete-only-{Guid.NewGuid():N}");
        var source = Path.Combine(root, "source");
        Directory.CreateDirectory(source);
        var sourceFile = Path.Combine(source, "keep.jpg");
        await File.WriteAllTextAsync(sourceFile, "keep me");
        File.SetLastWriteTimeUtc(sourceFile, DateTime.UtcNow.AddDays(-400));

        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);

        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        using var provider = BuildProvider(connection, clock);
        try
        {
            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();
                await db.Database.MigrateAsync();
                db.StagingMappings.Add(new StagingMapping
                {
                    Name = "Keep everything",
                    SourceLocalPath = source,
                    TargetNasRoot = root,
                    TargetDeviceLabel = "Camera",
                    PostIngestAction = PostIngestAction.KeepSource,
                    CreatedUtc = clock.GetUtcNow().UtcDateTime
                });
                await db.SaveChangesAsync();
            }

            var summary = await CreateRunner(provider, clock).DeleteOnlyAsync(1);

            Assert.NotNull(summary.Error);
            Assert.Equal(0, summary.Deleted);
            Assert.True(File.Exists(sourceFile));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static ServiceProvider BuildProvider(SqliteConnection connection, TimeProvider clock)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<FamilyPhotoSyncDbContext>(options => options.UseSqlite(connection));
        services.AddSingleton(clock);
        services.AddSingleton<IActivityLog, ActivityLog>();
        services.AddSingleton<IMediaDateResolver, FixedDateResolver>();
        services.AddSingleton<IAssetStorageService, AssetStorageService>();
        services.AddSingleton<ISmbSessionManager, StubSmbSessionManager>();
        services.AddSingleton<INasSettingsProvider, StubNasSettingsProvider>();
        services.AddSingleton<ISyncNotificationService, StubNotificationService>();

        return services.BuildServiceProvider();
    }

    private static StagingIngestRunner CreateRunner(ServiceProvider provider, TimeProvider clock) =>
        new(
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<ISmbSessionManager>(),
            provider.GetRequiredService<INasSettingsProvider>(),
            provider.GetRequiredService<IAssetStorageService>(),
            provider.GetRequiredService<IActivityLog>(),
            provider.GetRequiredService<ISyncNotificationService>(),
            new TestOptionsMonitor<StagingIngestOptions>(new StagingIngestOptions { FileSettleDelaySeconds = 0 }),
            new TestOptionsMonitor<AssetStorageOptions>(new AssetStorageOptions { AllowNonUncTargets = true }),
            clock,
            NullLogger<StagingIngestRunner>.Instance);
}
