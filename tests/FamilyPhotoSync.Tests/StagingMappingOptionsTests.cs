using FamilyPhotoSync.Core.Data;
using FamilyPhotoSync.Core.Options;
using FamilyPhotoSync.Core.Services;
using FamilyPhotoSync.Core.Smb;
using FamilyPhotoSync.Core.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FamilyPhotoSync.Tests;

public sealed class StagingMappingOptionsTests
{
    [Fact]
    public async Task Deletes_archived_source_only_after_keep_days_and_uses_custom_archive_folder()
    {
        var root = Path.Combine(Path.GetTempPath(), $"fps-staging-{Guid.NewGuid():N}");
        var source = Path.Combine(root, "source");
        var archive = Path.Combine(root, "archive");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(archive);
        var sourceFile = Path.Combine(source, "photo.jpg");
        await File.WriteAllTextAsync(sourceFile, "photo bytes");

        var clock = new MutableTimeProvider(new DateTimeOffset(2025, 1, 1, 12, 0, 0, TimeSpan.Zero));
        File.SetLastWriteTimeUtc(sourceFile, clock.GetUtcNow().UtcDateTime.AddDays(-2));

        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<FamilyPhotoSyncDbContext>(options => options.UseSqlite(connection));
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton<IActivityLog, ActivityLog>();
        services.AddSingleton<IMediaDateResolver, FixedDateResolver>();
        services.AddSingleton<IOptionsMonitor<AssetStorageOptions>>(
            new TestOptionsMonitor<AssetStorageOptions>(new AssetStorageOptions { AllowNonUncTargets = true }));
        services.AddSingleton<IAssetStorageService, AssetStorageService>();
        services.AddSingleton<ISmbSessionManager, StubSmbSessionManager>();
        services.AddSingleton<INasSettingsProvider, StubNasSettingsProvider>();
        services.AddSingleton<ISyncNotificationService, StubNotificationService>();
        services.AddSingleton<IOptionsMonitor<StagingIngestOptions>>(
            new TestOptionsMonitor<StagingIngestOptions>(new StagingIngestOptions
            {
                FileSettleDelaySeconds = 0
            }));

        using var provider = services.BuildServiceProvider();
        try
        {
            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();
                await db.Database.MigrateAsync();
                db.StagingMappings.Add(new StagingMapping
                {
                    Name = "Local import",
                    SourceLocalPath = source,
                    TargetNasRoot = archive,
                    TargetDeviceLabel = "Camera",
                    TargetSubfolder = "Family/Luca",
                    SourceKeepDays = 30,
                    PostIngestAction = PostIngestAction.DeleteSource,
                    CreatedUtc = clock.GetUtcNow().UtcDateTime
                });
                await db.SaveChangesAsync();
            }

            var runner = new StagingIngestRunner(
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

            var firstPass = await runner.RunMappingAsync(1);
            Assert.Equal(1, firstPass.Stored);
            Assert.True(File.Exists(sourceFile));
            Assert.True(File.Exists(Path.Combine(archive, "2025", "01", "Family", "Luca", "photo.jpg")));

            clock.Advance(TimeSpan.FromDays(29));
            await runner.RunMappingAsync(1);

            Assert.False(File.Exists(sourceFile));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
