using System.ComponentModel.DataAnnotations;
using FamilyPhotoSync.Core.Data;
using FamilyPhotoSync.Core.Options;
using FamilyPhotoSync.Core.Services;
using FamilyPhotoSync.Core.Storage;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FamilyPhotoSync.Server.Pages.Mappings;

public sealed class MappingForm
{
    public int Id { get; set; }

    [Required(ErrorMessage = "The mapping name is required.")]
    [StringLength(128)]
    [Display(Name = "Mapping name")]
    public string Name { get; set; } = string.Empty;

    [Required(ErrorMessage = "The source folder is required.")]
    [StringLength(1024)]
    [Display(Name = "Source folder (desktop PC)")]
    public string SourceLocalPath { get; set; } = string.Empty;

    [Required(ErrorMessage = "The NAS target root is required.")]
    [StringLength(1024)]
    [Display(Name = "Target NAS root (UNC)")]
    public string TargetNasRoot { get; set; } = string.Empty;

    [Required(ErrorMessage = "The device label is required.")]
    [StringLength(128)]
    [Display(Name = "Target folder label")]
    public string TargetDeviceLabel { get; set; } = string.Empty;

    [StringLength(200)]
    [Display(Name = "Custom archive folder")]
    public string? TargetSubfolder { get; set; }

    [Display(Name = "Store directly in the date folder (no subfolder)")]
    public bool StoreInDateRoot { get; set; }

    [Range(0, 3650, ErrorMessage = "Use a value between 0 and 3650 days.")]
    [Display(Name = "Keep source files for at least (days)")]
    public int SourceKeepDays { get; set; }

    [Display(Name = "Include subdirectories")]
    public bool IncludeSubdirectories { get; set; } = true;

    [Display(Name = "After ingest")]
    public PostIngestAction PostIngestAction { get; set; } = PostIngestAction.KeepSource;

    [Display(Name = "Enabled")]
    public bool IsEnabled { get; set; } = true;
}

public sealed class MappingEditModel(
    FamilyPhotoSyncDbContext db,
    IActivityLog activityLog,
    IOptionsMonitor<AssetStorageOptions> storageOptions) : PageModel
{
    [BindProperty]
    public MappingForm Form { get; set; } = new();

    public bool IsNew => Form.Id == 0;

    public async Task<IActionResult> OnGetAsync(int? id, CancellationToken cancellationToken)
    {
        if (id is null or 0)
        {
            return Page();
        }

        var mapping = await db.StagingMappings
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.Id == id, cancellationToken);

        if (mapping is null)
        {
            TempData["ErrorMessage"] = "The mapping no longer exists.";
            return RedirectToPage("/Mappings/Index");
        }

        Form = new MappingForm
        {
            Id = mapping.Id,
            Name = mapping.Name,
            SourceLocalPath = mapping.SourceLocalPath,
            TargetNasRoot = mapping.TargetNasRoot,
            TargetDeviceLabel = mapping.TargetDeviceLabel,
            TargetSubfolder = mapping.TargetSubfolder ?? mapping.TargetDeviceLabel,
            StoreInDateRoot = mapping.TargetSubfolder == string.Empty,
            SourceKeepDays = mapping.SourceKeepDays,
            IncludeSubdirectories = mapping.IncludeSubdirectories,
            PostIngestAction = mapping.PostIngestAction,
            IsEnabled = mapping.IsEnabled
        };

        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        var allowLocal = storageOptions.CurrentValue.AllowNonUncTargets;

        if (string.IsNullOrWhiteSpace(Form.SourceLocalPath) || !Path.IsPathFullyQualified(Form.SourceLocalPath.Trim()))
        {
            ModelState.AddModelError("Form.SourceLocalPath", "Use a fully qualified local path such as C:\\PhotoSyncStaging\\iPhone13Pro.");
        }

        var targetError = NasPath.GetValidationError(Form.TargetNasRoot, allowLocal);
        if (targetError is not null)
        {
            ModelState.AddModelError("Form.TargetNasRoot", targetError);
        }

        if (Form.TargetDeviceLabel.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            ModelState.AddModelError("Form.TargetDeviceLabel", "The label must be a valid folder name.");
        }

        string? normalizedSubfolder = null;
        if (!Form.StoreInDateRoot && !string.IsNullOrWhiteSpace(Form.TargetSubfolder))
        {
            normalizedSubfolder = ArchivePathBuilder.NormalizeSubfolder(Form.TargetSubfolder);
            if (normalizedSubfolder is null)
            {
                ModelState.AddModelError("Form.TargetSubfolder", "Use a relative folder path without traversal or more than 8 levels.");
            }
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var name = Form.Name.Trim();
        var duplicateName = await db.StagingMappings
            .AnyAsync(m => m.Name == name && m.Id != Form.Id, cancellationToken);

        if (duplicateName)
        {
            ModelState.AddModelError("Form.Name", "Another mapping already uses this name.");
            return Page();
        }

        StagingMapping mapping;

        if (Form.Id == 0)
        {
            mapping = new StagingMapping { CreatedUtc = DateTime.UtcNow };
            db.StagingMappings.Add(mapping);
        }
        else
        {
            var existing = await db.StagingMappings.FirstOrDefaultAsync(m => m.Id == Form.Id, cancellationToken);
            if (existing is null)
            {
                TempData["ErrorMessage"] = "The mapping no longer exists.";
                return RedirectToPage("/Mappings/Index");
            }

            mapping = existing;
        }

        mapping.Name = name;
        mapping.SourceLocalPath = Form.SourceLocalPath.Trim();
        mapping.TargetNasRoot = Form.TargetNasRoot.Trim().TrimEnd('\\');
        mapping.TargetDeviceLabel = Form.TargetDeviceLabel.Trim();
        mapping.TargetSubfolder = Form.StoreInDateRoot ? string.Empty : normalizedSubfolder;
        mapping.SourceKeepDays = Form.SourceKeepDays;
        mapping.IncludeSubdirectories = Form.IncludeSubdirectories;
        mapping.PostIngestAction = Form.PostIngestAction;
        mapping.IsEnabled = Form.IsEnabled;
        mapping.LastError = null;

        await db.SaveChangesAsync(cancellationToken);

        await activityLog.InfoAsync(
            ActivityCategories.Staging,
            Form.Id == 0 ? $"Staging mapping '{mapping.Name}' created." : $"Staging mapping '{mapping.Name}' updated.",
            cancellationToken: cancellationToken);

        TempData["StatusMessage"] = $"Mapping '{mapping.Name}' saved.";
        return RedirectToPage("/Mappings/Index");
    }
}
