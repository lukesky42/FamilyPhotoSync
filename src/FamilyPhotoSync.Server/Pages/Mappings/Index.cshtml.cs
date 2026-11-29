using FamilyPhotoSync.Core.Data;
using FamilyPhotoSync.Core.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace FamilyPhotoSync.Server.Pages.Mappings;

public sealed class MappingsIndexModel(
    FamilyPhotoSyncDbContext db,
    IStagingIngestRunner runner,
    IActivityLog activityLog) : PageModel
{
    public List<StagingMapping> Mappings { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Mappings = await db.StagingMappings
            .AsNoTracking()
            .OrderBy(m => m.Name)
            .ToListAsync(cancellationToken);
    }

    public async Task<IActionResult> OnPostToggleAsync(int id, CancellationToken cancellationToken)
    {
        var mapping = await db.StagingMappings.FirstOrDefaultAsync(m => m.Id == id, cancellationToken);
        if (mapping is null)
        {
            TempData["ErrorMessage"] = "The mapping no longer exists.";
            return RedirectToPage();
        }

        mapping.IsEnabled = !mapping.IsEnabled;
        await db.SaveChangesAsync(cancellationToken);

        TempData["StatusMessage"] = $"Mapping '{mapping.Name}' is now {(mapping.IsEnabled ? "enabled" : "disabled")}.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id, CancellationToken cancellationToken)
    {
        var mapping = await db.StagingMappings.FirstOrDefaultAsync(m => m.Id == id, cancellationToken);
        if (mapping is null)
        {
            TempData["ErrorMessage"] = "The mapping no longer exists.";
            return RedirectToPage();
        }

        db.StagingMappings.Remove(mapping);
        await db.SaveChangesAsync(cancellationToken);

        await activityLog.InfoAsync(ActivityCategories.Staging, $"Staging mapping '{mapping.Name}' deleted.", cancellationToken: cancellationToken);
        TempData["StatusMessage"] = $"Mapping '{mapping.Name}' deleted.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRunAsync(int id, CancellationToken cancellationToken)
    {
        var summary = await runner.RunMappingAsync(id, cancellationToken, alwaysNotify: true);

        if (summary.Error is not null)
        {
            TempData["ErrorMessage"] = $"Mapping '{summary.MappingName}': {summary.Error}";
        }
        else
        {
            TempData["StatusMessage"] =
                $"Mapping '{summary.MappingName}': {summary.Stored} stored, {summary.Duplicates} duplicate(s), {summary.Failed} failure(s), {summary.Deferred} waiting for the settle delay.";
        }

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeleteOnlyAsync(int id, CancellationToken cancellationToken)
    {
        var summary = await runner.DeleteOnlyAsync(id, cancellationToken);

        if (summary.Error is not null)
        {
            TempData["ErrorMessage"] = $"Mapping '{summary.MappingName}': {summary.Error}";
        }
        else
        {
            var kept = summary.Candidates - summary.Deleted - summary.Failed;
            TempData["StatusMessage"] =
                $"Mapping '{summary.MappingName}': deleted {summary.Deleted} archived source file(s)" +
                (summary.Failed > 0 ? $", {summary.Failed} could not be deleted" : string.Empty) +
                $". {kept} file(s) past the keep window had no archived copy.";
        }

        return RedirectToPage();
    }
}
