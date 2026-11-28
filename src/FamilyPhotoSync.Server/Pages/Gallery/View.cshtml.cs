using FamilyPhotoSync.Core.Data;
using FamilyPhotoSync.Core.Storage;
using FamilyPhotoSync.Server.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FamilyPhotoSync.Server.Pages.Gallery;

public sealed class GalleryViewModel(IArchiveBrowser browser) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public string? Path { get; set; }

    public string FileName { get; private set; } = string.Empty;

    public string Folder { get; private set; } = string.Empty;

    public string RelativePath { get; private set; } = string.Empty;

    public long SizeBytes { get; private set; }

    public DateTime LastWriteLocal { get; private set; }

    public bool IsVideo { get; private set; }

    public bool IsPreviewable { get; private set; }

    public int Year { get; private set; }

    public int Month { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        var fullPath = await browser.ResolveExistingFileAsync(Path, cancellationToken);
        if (fullPath is null)
        {
            return NotFound();
        }

        RelativePath = (Path ?? string.Empty).Trim().Replace('\\', '/').TrimStart('/');
        FileName = System.IO.Path.GetFileName(fullPath);
        LastWriteLocal = System.IO.File.GetLastWriteTime(fullPath);

        var info = new FileInfo(fullPath);
        SizeBytes = info.Exists ? info.Length : 0;

        var segments = RelativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length >= 2 && int.TryParse(segments[0], out var year) && int.TryParse(segments[1], out var month))
        {
            Year = year;
            Month = month;
            Folder = segments.Length > 3 ? string.Join('/', segments[2..^1]) : string.Empty;
        }

        IsVideo = MediaFileTypes.Classify(FileName) == MediaKind.Video;
        IsPreviewable = !IsVideo && System.IO.Path.GetExtension(FileName).ToLowerInvariant()
            is ".jpg" or ".jpeg" or ".png" or ".webp" or ".bmp" or ".gif" or ".tif" or ".tiff";

        return Page();
    }
}
