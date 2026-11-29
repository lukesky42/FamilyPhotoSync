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

    /// <summary>Target subfolder filter: empty = all, <c>(root)</c> = date-folder root, else a subfolder.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Folder { get; set; }

    public IReadOnlyList<ArchiveEntry> Entries { get; private set; } = [];

    public IReadOnlyList<GalleryFolderOption> Folders { get; private set; } = [];

    public string MonthTitle { get; private set; } = string.Empty;

    public string? FolderLabel { get; private set; }

    public long TotalBytes => Entries.Sum(e => e.SizeBytes);

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (Year is < 1990 or > 2200 || Month is < 1 or > 12)
        {
            return RedirectToPage("/Gallery/Index");
        }

        MonthTitle = new DateTime(Year, Month, 1).ToString("MMMM yyyy");

        var all = await browser.ListMonthAsync(Year, Month, cancellationToken: cancellationToken);
        Folders = GalleryFolderOption.From(all.Select(e => e.Subfolder));

        var filter = ArchiveBrowser.NormalizeFolderFilter(Folder);
        Entries = filter is null
            ? all
            : all.Where(e => string.Equals(e.Subfolder, filter, StringComparison.OrdinalIgnoreCase)).ToList();

        FolderLabel = string.IsNullOrWhiteSpace(Folder)
            ? null
            : Folders.FirstOrDefault(f => string.Equals(f.Token, Folder, StringComparison.OrdinalIgnoreCase))?.Label ?? Folder;

        return Page();
    }
}
