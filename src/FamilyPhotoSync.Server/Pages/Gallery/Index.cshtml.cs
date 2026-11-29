using FamilyPhotoSync.Server.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FamilyPhotoSync.Server.Pages.Gallery;

public sealed class GalleryIndexModel(IArchiveBrowser browser) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public string? Folder { get; set; }

    public IReadOnlyList<ArchiveMonthSummary> Months { get; private set; } = [];

    public IReadOnlyList<GalleryFolderOption> Folders { get; private set; } = [];

    public long TotalFiles { get; private set; }

    public long TotalBytes { get; private set; }

    public bool HasMedia { get; private set; }

    /// <summary>Friendly name of the active filter, or <c>null</c> when every folder is shown.</summary>
    public string? FolderLabel { get; private set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        var summary = await browser.GetSummaryAsync(Folder, cancellationToken);

        Months = summary.Months;
        Folders = GalleryFolderOption.From(summary.Subfolders);
        TotalFiles = Months.Sum(m => m.FileCount);
        TotalBytes = Months.Sum(m => m.TotalBytes);

        // An empty archive is either an empty NAS or an unreachable one; the Thumbnail/download
        // endpoints surface the real error, so keep the page friendly either way.
        HasMedia = summary.TotalFiles > 0;

        FolderLabel = string.IsNullOrWhiteSpace(Folder)
            ? null
            : Folders.FirstOrDefault(f => string.Equals(f.Token, Folder, StringComparison.OrdinalIgnoreCase))?.Label ?? Folder;
    }
}
