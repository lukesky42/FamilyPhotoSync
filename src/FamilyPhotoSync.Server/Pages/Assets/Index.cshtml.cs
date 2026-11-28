using FamilyPhotoSync.Core.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace FamilyPhotoSync.Server.Pages.Assets;

public sealed class AssetsIndexModel(FamilyPhotoSyncDbContext db) : PageModel
{
    public const int PageSize = 25;

    [BindProperty(SupportsGet = true)]
    public string? Label { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Query { get; set; }

    [BindProperty(SupportsGet = true)]
    public int PageNumber { get; set; } = 1;

    public int TotalCount { get; private set; }

    public int TotalPages { get; private set; } = 1;

    public List<SyncedAsset> Assets { get; private set; } = [];

    public List<string> Labels { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        PageNumber = Math.Max(1, PageNumber);

        Labels = await db.SyncedAssets
            .AsNoTracking()
            .Select(a => a.SourceLabel)
            .Distinct()
            .OrderBy(l => l)
            .ToListAsync(cancellationToken);

        IQueryable<SyncedAsset> query = db.SyncedAssets.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(Label))
        {
            query = query.Where(a => a.SourceLabel == Label);
        }

        if (!string.IsNullOrWhiteSpace(Query))
        {
            var term = Query.Trim();
            query = query.Where(a => a.StoredFileName.Contains(term) || a.RelativePath.Contains(term));
        }

        TotalCount = await query.CountAsync(cancellationToken);
        TotalPages = Math.Max(1, (int)Math.Ceiling(TotalCount / (double)PageSize));

        if (PageNumber > TotalPages)
        {
            PageNumber = TotalPages;
        }

        Assets = await query
            .OrderByDescending(a => a.CapturedAtLocal)
            .ThenByDescending(a => a.Id)
            .Skip((PageNumber - 1) * PageSize)
            .Take(PageSize)
            .ToListAsync(cancellationToken);
    }
}
