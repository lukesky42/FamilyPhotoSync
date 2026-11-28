using FamilyPhotoSync.Server.Infrastructure;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FamilyPhotoSync.Server.Pages.Gallery;

public sealed class GalleryIndexModel(IArchiveBrowser browser) : PageModel
{
    public IReadOnlyList<ArchiveMonthSummary> Months { get; private set; } = [];

    public long TotalFiles { get; private set; }

    public long TotalBytes { get; private set; }

    public bool NasAvailable { get; private set; } = true;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Months = await browser.ListMonthsAsync(cancellationToken);
        TotalFiles = Months.Sum(m => m.FileCount);
        TotalBytes = Months.Sum(m => m.TotalBytes);

        // An empty archive is either an empty NAS or an unreachable one; the Thumbnail/download
        // endpoints surface the real error, so keep the page friendly either way.
        NasAvailable = Months.Count > 0;
    }
}
