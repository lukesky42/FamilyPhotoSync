using FamilyPhotoSync.Core.Data;
using FamilyPhotoSync.Core.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FamilyPhotoSync.Core.Services;

/// <summary>Creates the SQLite catalog, seeds staging mappings and migrates bootstrap secrets.</summary>
public static class DatabaseBootstrapper
{
    public static async Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("FamilyPhotoSync.Startup");

        await db.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);

        var staging = services.GetRequiredService<IOptions<StagingIngestOptions>>().Value;
        if (!await db.StagingMappings.AnyAsync(cancellationToken).ConfigureAwait(false) && staging.Mappings.Count > 0)
        {
            var now = DateTime.UtcNow;
            foreach (var mapping in staging.Mappings)
            {
                db.StagingMappings.Add(new StagingMapping
                {
                    Name = mapping.Name,
                    SourceLocalPath = mapping.SourceLocalPath,
                    TargetNasRoot = mapping.TargetNasRoot,
                    TargetDeviceLabel = mapping.TargetDeviceLabel,
                    TargetSubfolder = mapping.TargetSubfolder,
                    SourceKeepDays = mapping.SourceKeepDays,
                    IncludeSubdirectories = mapping.IncludeSubdirectories,
                    PostIngestAction = Enum.TryParse<PostIngestAction>(mapping.PostIngestAction, ignoreCase: true, out var action)
                        ? action
                        : PostIngestAction.KeepSource,
                    IsEnabled = mapping.IsEnabled,
                    CreatedUtc = now
                });
            }

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            logger.LogInformation("Seeded {Count} staging mapping(s) from appsettings.json.", staging.Mappings.Count);
        }

        await scope.ServiceProvider.GetRequiredService<INasSettingsProvider>().InitializeAsync(cancellationToken).ConfigureAwait(false);
        await scope.ServiceProvider.GetRequiredService<ISmtpSettingsProvider>().InitializeAsync(cancellationToken).ConfigureAwait(false);
    }
}
