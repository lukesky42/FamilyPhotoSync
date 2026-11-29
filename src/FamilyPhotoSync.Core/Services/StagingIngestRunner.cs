using FamilyPhotoSync.Core.Data;
using FamilyPhotoSync.Core.Options;
using FamilyPhotoSync.Core.Smb;
using FamilyPhotoSync.Core.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FamilyPhotoSync.Core.Services;

public sealed record StagingIngestSummary(
    int MappingId,
    string MappingName,
    int FilesScanned,
    int Stored,
    int Duplicates,
    int Failed,
    int Deferred,
    string? Error)
{
    public bool HasWork => Stored > 0 || Duplicates > 0 || Failed > 0;

    public static StagingIngestSummary Empty(int id, string name, string? error = null) =>
        new(id, name, 0, 0, 0, 0, 0, error);
}

/// <summary>One polling pass over the configured desktop staging folders (spec §4).</summary>
public interface IStagingIngestRunner
{
    Task<IReadOnlyList<StagingIngestSummary>> RunAllAsync(CancellationToken cancellationToken = default, bool alwaysNotify = false);

    Task<StagingIngestSummary> RunMappingAsync(int mappingId, CancellationToken cancellationToken = default, bool alwaysNotify = false);
}

public sealed class StagingIngestRunner(
    IServiceScopeFactory scopeFactory,
    ISmbSessionManager smbSession,
    INasSettingsProvider nasSettings,
    IAssetStorageService storage,
    IActivityLog activityLog,
    ISyncNotificationService notifications,
    IOptionsMonitor<StagingIngestOptions> ingestOptions,
    IOptionsMonitor<AssetStorageOptions> storageOptions,
    TimeProvider timeProvider,
    ILogger<StagingIngestRunner> logger) : IStagingIngestRunner
{
    private static readonly TimeSpan LedgerRetention = TimeSpan.FromDays(180);

    public async Task<IReadOnlyList<StagingIngestSummary>> RunAllAsync(
        CancellationToken cancellationToken = default,
        bool alwaysNotify = false)
    {
        List<StagingMapping> mappings;

        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();
            mappings = await db.StagingMappings
                .AsNoTracking()
                .Where(m => m.IsEnabled)
                .OrderBy(m => m.Id)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            await PruneLedgerAsync(db, cancellationToken).ConfigureAwait(false);
        }

        var summaries = new List<StagingIngestSummary>(mappings.Count);

        foreach (var mapping in mappings)
        {
            cancellationToken.ThrowIfCancellationRequested();
            summaries.Add(await RunAsync(mapping, cancellationToken).ConfigureAwait(false));
        }

        await NotifyAsync(summaries, alwaysNotify, cancellationToken).ConfigureAwait(false);

        return summaries;
    }

    public async Task<StagingIngestSummary> RunMappingAsync(
        int mappingId,
        CancellationToken cancellationToken = default,
        bool alwaysNotify = false)
    {
        StagingIngestSummary summary;

        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();
            var mapping = await db.StagingMappings.AsNoTracking().FirstOrDefaultAsync(m => m.Id == mappingId, cancellationToken)
                .ConfigureAwait(false);

            summary = mapping is null
                ? StagingIngestSummary.Empty(mappingId, $"#{mappingId}", "The mapping does not exist.")
                : await RunAsync(mapping, cancellationToken).ConfigureAwait(false);
        }

        await NotifyAsync([summary], alwaysNotify, cancellationToken).ConfigureAwait(false);
        return summary;
    }

    /// <summary>
    /// Emails one report per pass. Automatic polling only reports when files were actually stored
    /// (a misconfigured mapping would otherwise send a mail every 30 seconds); manual runs always report.
    /// </summary>
    private async Task NotifyAsync(
        IReadOnlyList<StagingIngestSummary> summaries,
        bool always,
        CancellationToken cancellationToken)
    {
        if (summaries.Count == 0 || (!always && summaries.All(s => s.Stored == 0)))
        {
            return;
        }

        var report = SyncReports.ForStaging(summaries, timeProvider.GetUtcNow().UtcDateTime);
        await notifications.NotifyAsync(report, cancellationToken).ConfigureAwait(false);
    }

    private async Task<StagingIngestSummary> RunAsync(StagingMapping mapping, CancellationToken cancellationToken)
    {
        var options = ingestOptions.CurrentValue;
        var storageOptionsValue = storageOptions.CurrentValue;

        var rootError = NasPath.GetValidationError(mapping.TargetNasRoot, storageOptionsValue.AllowNonUncTargets);
        if (rootError is not null)
        {
            return await FailAsync(mapping, $"Target path rejected: {rootError}", cancellationToken).ConfigureAwait(false);
        }

        if (string.IsNullOrWhiteSpace(mapping.SourceLocalPath) || !Directory.Exists(mapping.SourceLocalPath))
        {
            return await WarnAsync(mapping, $"Source folder '{mapping.SourceLocalPath}' is not available.", cancellationToken)
                .ConfigureAwait(false);
        }

        if (NasPath.IsUncPath(mapping.TargetNasRoot))
        {
            var nas = await nasSettings.GetConnectionSettingsAsync(cancellationToken).ConfigureAwait(false);
            var connection = await smbSession.EnsureConnectedAsync(nas, cancellationToken).ConfigureAwait(false);
            if (!connection.Connected)
            {
                return await FailAsync(mapping, $"NAS session unavailable: {connection.Error}", cancellationToken).ConfigureAwait(false);
            }
        }

        var ledgerKeys = await LoadLedgerKeysAsync(mapping.Id, cancellationToken).ConfigureAwait(false);

        int scanned = 0, stored = 0, duplicates = 0, failed = 0, deferred = 0, newlyProcessed = 0;
        string? firstError = null;
        var settleCutoffUtc = timeProvider.GetUtcNow().UtcDateTime.AddSeconds(-Math.Max(0, options.FileSettleDelaySeconds));

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(
                    mapping.SourceLocalPath,
                    "*",
                    mapping.IncludeSubdirectories ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return await FailAsync(mapping, $"Cannot enumerate '{mapping.SourceLocalPath}': {ex.Message}", cancellationToken)
                .ConfigureAwait(false);
        }

        foreach (var filePath in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (options.MaxFilesPerPass > 0 && newlyProcessed >= options.MaxFilesPerPass)
            {
                break;
            }

            var fileName = Path.GetFileName(filePath);
            if (!MediaFileTypes.IsAllowed(fileName, options.AllowedExtensions))
            {
                continue;
            }

            FileInfo fileInfo;
            try
            {
                fileInfo = new FileInfo(filePath);
                if (!fileInfo.Exists)
                {
                    continue;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            scanned++;

            if (fileInfo.LastWriteTimeUtc > settleCutoffUtc)
            {
                deferred++;
                continue;
            }

            var ledgerKey = BuildLedgerKey(filePath, fileInfo.Length, fileInfo.LastWriteTimeUtc);
            if (ledgerKeys.Contains(ledgerKey))
            {
                duplicates++;
                continue;
            }

            IngestResult result;
            try
            {
                await using var stream = new FileStream(
                    filePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    bufferSize: 128 * 1024,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);

                result = await storage.IngestAsync(
                    new IngestRequest
                    {
                        Content = stream,
                        SourceLabel = mapping.TargetDeviceLabel,
                        TargetNasRoot = mapping.TargetNasRoot,
                        FileName = fileName,
                        CapturedDateFallback = fileInfo.CreationTime == DateTime.MinValue ? fileInfo.LastWriteTime : fileInfo.CreationTime,
                        Origin = IngestOrigin.StagingIngest,
                        StagingMappingId = mapping.Id
                    },
                    cancellationToken).ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                failed++;
                firstError ??= ex.Message;
                logger.LogDebug(ex, "Skipping locked file {File}", filePath);
                continue;
            }

            newlyProcessed++;

            switch (result.Status)
            {
                case IngestStatus.Stored:
                    stored++;
                    await RecordLedgerAsync(mapping.Id, filePath, fileInfo, "Stored", cancellationToken).ConfigureAwait(false);
                    ledgerKeys.Add(ledgerKey);
                    await ApplyPostIngestActionAsync(mapping, filePath, cancellationToken).ConfigureAwait(false);
                    break;

                case IngestStatus.Duplicate:
                    duplicates++;
                    await RecordLedgerAsync(mapping.Id, filePath, fileInfo, "Duplicate", cancellationToken).ConfigureAwait(false);
                    ledgerKeys.Add(ledgerKey);
                    await ApplyPostIngestActionAsync(mapping, filePath, cancellationToken).ConfigureAwait(false);
                    break;

                default:
                    failed++;
                    firstError ??= result.Message;
                    await activityLog.WarnAsync(
                        ActivityCategories.Staging,
                        $"Failed to ingest '{fileName}' from '{mapping.Name}'.",
                        result.Message,
                        cancellationToken).ConfigureAwait(false);
                    break;
            }
        }

        await CompleteRunAsync(mapping.Id, stored, firstError, cancellationToken).ConfigureAwait(false);

        return new StagingIngestSummary(mapping.Id, mapping.Name, scanned, stored, duplicates, failed, deferred, firstError);
    }

    private async Task ApplyPostIngestActionAsync(StagingMapping mapping, string filePath, CancellationToken cancellationToken)
    {
        if (mapping.PostIngestAction != PostIngestAction.DeleteSource)
        {
            return;
        }

        try
        {
            File.Delete(filePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await activityLog.WarnAsync(
                ActivityCategories.Staging,
                $"Ingested '{Path.GetFileName(filePath)}' but could not delete the source file.",
                ex.Message,
                cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<HashSet<string>> LoadLedgerKeysAsync(int mappingId, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();

        var cutoff = timeProvider.GetUtcNow().UtcDateTime - LedgerRetention;
        var entries = await db.StagingLedger
            .AsNoTracking()
            .Where(l => l.StagingMappingId == mappingId && l.ProcessedUtc >= cutoff)
            .Select(l => new { l.SourcePath, l.SizeBytes, l.LastWriteUtc })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return entries
            .Select(e => BuildLedgerKey(e.SourcePath, e.SizeBytes, e.LastWriteUtc))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private async Task RecordLedgerAsync(
        int mappingId,
        string filePath,
        FileInfo fileInfo,
        string outcome,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();
            var normalizedLastWrite = NormalizeLastWrite(fileInfo.LastWriteTimeUtc);

            var exists = await db.StagingLedger
                .AnyAsync(
                    l => l.StagingMappingId == mappingId
                         && l.SourcePath == filePath
                         && l.SizeBytes == fileInfo.Length
                         && l.LastWriteUtc == normalizedLastWrite,
                    cancellationToken)
                .ConfigureAwait(false);

            if (exists)
            {
                return;
            }

            db.StagingLedger.Add(new StagingLedgerEntry
            {
                StagingMappingId = mappingId,
                SourcePath = filePath,
                SizeBytes = fileInfo.Length,
                LastWriteUtc = normalizedLastWrite,
                ProcessedUtc = timeProvider.GetUtcNow().UtcDateTime,
                Outcome = outcome
            });

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex)
        {
            logger.LogDebug(ex, "Ledger entry for {File} already exists.", filePath);
        }
    }

    private async Task CompleteRunAsync(int mappingId, int stored, string? error, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();
        var mapping = await db.StagingMappings.FirstOrDefaultAsync(m => m.Id == mappingId, cancellationToken).ConfigureAwait(false);
        if (mapping is null)
        {
            return;
        }

        mapping.LastRunUtc = timeProvider.GetUtcNow().UtcDateTime;
        mapping.LastError = error;
        mapping.TotalFilesIngested += stored;

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<StagingIngestSummary> FailAsync(StagingMapping mapping, string error, CancellationToken cancellationToken)
    {
        logger.LogWarning("Staging mapping {Mapping} failed: {Error}", mapping.Name, error);

        await activityLog.ErrorAsync(ActivityCategories.Staging, $"Mapping '{mapping.Name}': {error}", cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        await CompleteRunAsync(mapping.Id, 0, error, cancellationToken).ConfigureAwait(false);
        return StagingIngestSummary.Empty(mapping.Id, mapping.Name, error);
    }

    private async Task<StagingIngestSummary> WarnAsync(StagingMapping mapping, string message, CancellationToken cancellationToken)
    {
        logger.LogDebug("Staging mapping {Mapping} skipped: {Message}", mapping.Name, message);
        await CompleteRunAsync(mapping.Id, 0, null, cancellationToken).ConfigureAwait(false);
        return StagingIngestSummary.Empty(mapping.Id, mapping.Name, message);
    }

    private async Task PruneLedgerAsync(FamilyPhotoSyncDbContext db, CancellationToken cancellationToken)
    {
        var cutoff = timeProvider.GetUtcNow().UtcDateTime - LedgerRetention;

        try
        {
            await db.StagingLedger
                .Where(l => l.ProcessedUtc < cutoff)
                .ExecuteDeleteAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Ledger pruning skipped.");
        }
    }

    private static string BuildLedgerKey(string path, long size, DateTime lastWriteUtc) =>
        $"{path}|{size}|{NormalizeLastWrite(lastWriteUtc):O}";

    /// <summary>SQLite stores <see cref="DateTime"/> with sub-millisecond precision trimmed; match that.</summary>
    private static DateTime NormalizeLastWrite(DateTime value) =>
        new(value.Ticks - (value.Ticks % TimeSpan.TicksPerMillisecond), DateTimeKind.Utc);
}
