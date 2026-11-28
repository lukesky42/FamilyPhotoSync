using FamilyPhotoSync.Core.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace FamilyPhotoSync.Server.Pages.Activity;

public sealed class ActivityIndexModel(FamilyPhotoSyncDbContext db) : PageModel
{
    public const int PageSize = 50;

    [BindProperty(SupportsGet = true)]
    public string? Level { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Category { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Query { get; set; }

    [BindProperty(SupportsGet = true)]
    public int PageNumber { get; set; } = 1;

    public int TotalCount { get; private set; }

    public int TotalPages { get; private set; } = 1;

    public List<IngestLogEntry> Entries { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        PageNumber = Math.Max(1, PageNumber);

        IQueryable<IngestLogEntry> query = db.IngestLog.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(Level))
        {
            query = query.Where(l => l.Level == Level);
        }

        if (!string.IsNullOrWhiteSpace(Category))
        {
            query = query.Where(l => l.Category == Category);
        }

        if (!string.IsNullOrWhiteSpace(Query))
        {
            var term = Query.Trim();
            query = query.Where(l => l.Message.Contains(term));
        }

        TotalCount = await query.CountAsync(cancellationToken);
        TotalPages = Math.Max(1, (int)Math.Ceiling(TotalCount / (double)PageSize));

        if (PageNumber > TotalPages)
        {
            PageNumber = TotalPages;
        }

        Entries = await query
            .OrderByDescending(l => l.TimestampUtc)
            .Skip((PageNumber - 1) * PageSize)
            .Take(PageSize)
            .ToListAsync(cancellationToken);
    }
}
