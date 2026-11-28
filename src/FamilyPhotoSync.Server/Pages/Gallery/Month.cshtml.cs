using FamilyPhotoSync.Server.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FamilyPhotoSync.Server.Pages.Gallery;

public sealed class GalleryMonthModel(IArchiveBrowser browser) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public int Year { get; set; }

    [BindProperty(SupportsGet = true)]
    public int Month { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Folder { get; set; }

    public IReadOnlyList<ArchiveEntry> Entries { get; private set; } = [];

    public IReadOnlyList<string> Folders { get; private set; } = [];

    public string MonthTitle { get; private set; } = string.Empty;

    public long TotalBytes => Entries.Sum(e => e.SizeBytes);

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (Year is < 1990 or > 2200 || Month is < 1 or > 12)
        {
            return RedirectToPage("/Gallery/Index");
        }

        MonthTitle = new DateTime(Year, Month, 1).ToString("MMMM yyyy");

        var all = await browser.ListMonthAsync(Year, Month, cancellationToken);
        Folders = all.Select(e => e.Folder).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f).ToList();

        Entries = string.IsNullOrEmpty(Folder)
            ? all
            : all.Where(e => string.Equals(e.Folder, Folder, StringComparison.OrdinalIgnoreCase)).ToList();

        return Page();
    }
}
