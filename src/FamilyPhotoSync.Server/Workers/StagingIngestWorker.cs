using FamilyPhotoSync.Core.Data;
using FamilyPhotoSync.Core.Options;
using FamilyPhotoSync.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FamilyPhotoSync.Server.Workers;

/// <summary>
/// Polls the configured desktop staging folders and routes new files to the NAS (spec §4).
/// </summary>
public sealed class StagingIngestWorker(
    IServiceScopeFactory scopeFactory,
    IStagingIngestRunner runner,
    IOptionsMonitor<StagingIngestOptions> options,
    TimeProvider timeProvider,
    ILogger<StagingIngestWorker> logger) : BackgroundService
{
    private static readonly TimeSpan StaleStagingFileAge = TimeSpan.FromHours(6);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Give startup (NAS connection, DB warm-up) a moment before the first pass.
        await DelayAsync(TimeSpan.FromSeconds(5), stoppingToken).ConfigureAwait(false);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var summaries = await runner.RunAllAsync(stoppingToken).ConfigureAwait(false);

                foreach (var summary in summaries.Where(s => s.HasWork || s.Error is not null))
                {
                    logger.LogInformation(
                        "Staging pass {Mapping}: scanned={Scanned} stored={Stored} duplicates={Duplicates} failed={Failed} deferred={Deferred} {Error}",
                        summary.MappingName, summary.FilesScanned, summary.Stored, summary.Duplicates, summary.Failed, summary.Deferred, summary.Error);
                }

                await SweepStagingAreasAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Staging ingest pass failed.");
            }

            var interval = TimeSpan.FromSeconds(Math.Max(5, options.CurrentValue.PollingIntervalSeconds));
            await DelayAsync(interval, stoppingToken).ConfigureAwait(false);
        }
    }

    /// <summary>Removes abandoned <c>.tmp</c> files left behind by interrupted uploads.</summary>
    private async Task SweepStagingAreasAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();
            var roots = await db.StagingMappings
                .AsNoTracking()
                .Select(m => m.TargetNasRoot)
                .Distinct()
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var cleanupOptions = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<AssetStorageOptions>>().CurrentValue;
            var cutoff = timeProvider.GetUtcNow().UtcDateTime - StaleStagingFileAge;

            foreach (var root in roots)
            {
                var stagingDirectory = Path.Combine(root.TrimEnd('\\'), cleanupOptions.StagingFolderName);
                if (!Directory.Exists(stagingDirectory))
                {
                    continue;
                }

                foreach (var file in Directory.EnumerateFiles(stagingDirectory, "*.tmp"))
                {
                    try
                    {
                        if (File.GetLastWriteTimeUtc(file) < cutoff)
                        {
                            File.Delete(file);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Next sweep will retry.
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Staging area sweep skipped.");
        }
    }

    private static async Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Shutdown requested.
        }
    }
}
