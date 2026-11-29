using FamilyPhotoSync.Core.Data;
using FamilyPhotoSync.Core.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace FamilyPhotoSync.Server.Pages;

public sealed class IndexModel(
    FamilyPhotoSyncDbContext db,
    NasStatusState nasState,
    INasMonitorService nasMonitor,
    IStagingIngestRunner stagingRunner,
    TimeProvider timeProvider) : PageModel
{
    public NasStatusSnapshot Nas { get; private set; } = nasState.Current;

    public int TotalAssets { get; private set; }

    public long TotalBytes { get; private set; }

    public int AssetsLast24Hours { get; private set; }

    public long BytesLast24Hours { get; private set; }

    public int EnabledDevices { get; private set; }

    public List<SyncedAsset> RecentAssets { get; private set; } = [];

    public List<IngestLogEntry> RecentActivity { get; private set; } = [];

    public List<StagingMapping> Mappings { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Nas = nasState.Current;
        var since = timeProvider.GetUtcNow().UtcDateTime.AddHours(-24);

        TotalAssets = await db.SyncedAssets.CountAsync(cancellationToken);
        TotalBytes = await db.SyncedAssets.SumAsync(a => a.SizeBytes, cancellationToken);
        AssetsLast24Hours = await db.SyncedAssets.CountAsync(a => a.SyncedAtUtc >= since, cancellationToken);
        BytesLast24Hours = await db.SyncedAssets
            .Where(a => a.SyncedAtUtc >= since)
            .SumAsync(a => a.SizeBytes, cancellationToken);
        EnabledDevices = await db.AndroidDevices.CountAsync(d => d.IsEnabled, cancellationToken);

        RecentAssets = await db.SyncedAssets
            .AsNoTracking()
            .OrderByDescending(a => a.SyncedAtUtc)
            .Take(8)
            .ToListAsync(cancellationToken);

        RecentActivity = await db.IngestLog
            .AsNoTracking()
            .OrderByDescending(l => l.TimestampUtc)
            .Take(12)
            .ToListAsync(cancellationToken);

        Mappings = await db.StagingMappings
            .AsNoTracking()
            .OrderBy(m => m.Name)
            .ToListAsync(cancellationToken);
    }

    public async Task<IActionResult> OnPostCheckNasAsync(CancellationToken cancellationToken)
    {
        var snapshot = await nasMonitor.CheckAsync(cancellationToken);
        TempData[snapshot.Connected ? "StatusMessage" : "ErrorMessage"] = snapshot.Connected
            ? $"NAS share {snapshot.ShareRoot} is reachable."
            : $"NAS health check failed: {snapshot.Error}";

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRunStagingAsync(CancellationToken cancellationToken)
    {
        var summaries = await stagingRunner.RunAllAsync(cancellationToken, alwaysNotify: true);

        if (summaries.Count == 0)
        {
            TempData["StatusMessage"] = "No enabled staging mappings to process.";
            return RedirectToPage();
        }

        var stored = summaries.Sum(s => s.Stored);
        var duplicates = summaries.Sum(s => s.Duplicates);
        var failed = summaries.Sum(s => s.Failed);

        TempData[failed > 0 ? "ErrorMessage" : "StatusMessage"] =
            $"Staging pass finished: {stored} stored, {duplicates} duplicate(s), {failed} failure(s).";

        return RedirectToPage();
    }
}
