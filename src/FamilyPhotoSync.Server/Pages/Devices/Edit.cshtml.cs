using System.ComponentModel.DataAnnotations;
using FamilyPhotoSync.Core.Data;
using FamilyPhotoSync.Core.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace FamilyPhotoSync.Server.Pages.Devices;

public sealed class DeviceForm
{
    public int Id { get; set; }

    [Required(ErrorMessage = "The device name is required.")]
    [StringLength(128)]
    [Display(Name = "Device name")]
    public string Name { get; set; } = string.Empty;

    [StringLength(128)]
    [Display(Name = "Platform")]
    public string PlatformLabel { get; set; } = "Android";

    [StringLength(200)]
    [Display(Name = "Target folder")]
    public string? TargetSubfolder { get; set; }

    [Display(Name = "Store directly in the month folder (no device subfolder)")]
    public bool StoreInMonthRoot { get; set; }

    [StringLength(1024)]
    [Display(Name = "NAS target path (full)")]
    public string? TargetNasRoot { get; set; }

    [Range(0, 3650, ErrorMessage = "Use a value between 0 and 3650 days.")]
    [Display(Name = "Retention override (days)")]
    public int? RetentionDaysOverride { get; set; }

    [Display(Name = "Enabled")]
    public bool IsEnabled { get; set; } = true;

    [Display(Name = "Automatic backup (configured here, obeyed by the phone)")]
    public bool ScheduleEnabled { get; set; }

    [Display(Name = "Frequency")]
    public ScheduleFrequency ScheduleFrequency { get; set; } = ScheduleFrequency.Daily;

    [Range(0, 23)]
    [Display(Name = "Hour (0-23)")]
    public int ScheduleHour { get; set; } = 2;

    [Range(0, 59)]
    [Display(Name = "Minute")]
    public int ScheduleMinute { get; set; }

    [Display(Name = "Day of week (weekly only)")]
    public int ScheduleDayOfWeek { get; set; }
}

public sealed class DeviceEditModel(
    IAndroidDeviceService devices,
    IActivityLog activityLog,
    Microsoft.Extensions.Options.IOptionsMonitor<Core.Options.AndroidClientPolicyOptions> clientPolicy) : PageModel
{
    [BindProperty]
    public DeviceForm Form { get; set; } = new();

    public bool IsNew => Form.Id == 0;

    public IReadOnlyList<string> WeekDays { get; } =
        ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];

    public static DeviceForm FromDevice(AndroidDevice device) => new()
    {
        Id = device.Id,
        Name = device.Name,
        PlatformLabel = device.PlatformLabel,
        TargetSubfolder = device.TargetSubfolder,
        StoreInMonthRoot = string.IsNullOrEmpty(device.TargetSubfolder),
        TargetNasRoot = device.TargetNasRoot,
        RetentionDaysOverride = device.RetentionDaysOverride,
        IsEnabled = device.IsEnabled,
        ScheduleEnabled = device.ScheduleEnabled,
        ScheduleFrequency = device.ScheduleFrequency,
        ScheduleHour = device.ScheduleHour,
        ScheduleMinute = device.ScheduleMinute,
        ScheduleDayOfWeek = device.ScheduleDayOfWeek
    };

    public async Task<IActionResult> OnGetAsync(int? id, CancellationToken cancellationToken)
    {
        if (id is null or 0)
        {
            var policy = clientPolicy.CurrentValue;
            Form = new DeviceForm
            {
                ScheduleHour = Math.Clamp(policy.PreferredSyncHour, 0, 23),
                ScheduleEnabled = false
            };
            return Page();
        }

        var device = await devices.GetAsync(id.Value, cancellationToken);
        if (device is null)
        {
            TempData["ErrorMessage"] = "The device no longer exists.";
            return RedirectToPage("/Devices/Index");
        }

        Form = FromDevice(device);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return Page();
        }

        var upsert = new DeviceUpsert(
            Form.Name,
            Form.PlatformLabel,
            Form.StoreInMonthRoot ? "/" : Form.TargetSubfolder,
            Form.RetentionDaysOverride,
            Form.IsEnabled,
            Form.ScheduleEnabled,
            Form.ScheduleFrequency,
            Form.ScheduleHour,
            Form.ScheduleMinute,
            Form.ScheduleDayOfWeek,
            Form.TargetNasRoot);

        try
        {
            if (Form.Id == 0)
            {
                var enrollment = await devices.CreateAsync(upsert, cancellationToken);
                await activityLog.InfoAsync(
                    ActivityCategories.Android,
                    $"Device '{enrollment.Name}' enrolled for backups.",
                    cancellationToken: cancellationToken);

                TempData["StatusMessage"] = $"Device '{enrollment.Name}' created. Scan its QR code to onboard the phone.";
                return RedirectToPage("/Devices/Index", new { qr = enrollment.DeviceId });
            }

            var updated = await devices.UpdateAsync(Form.Id, upsert, cancellationToken);
            if (!updated)
            {
                TempData["ErrorMessage"] = "The device no longer exists.";
                return RedirectToPage("/Devices/Index");
            }

            await activityLog.InfoAsync(
                ActivityCategories.Android,
                $"Device '{upsert.Name}' settings updated (target '{DisplayTarget(upsert.TargetSubfolder)}').",
                cancellationToken: cancellationToken);

            TempData["StatusMessage"] = $"Device '{upsert.Name}' updated.";
            return RedirectToPage("/Devices/Index");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            ModelState.AddModelError("Form.Name", ex.Message);
            return Page();
        }
    }

    private static string DisplayTarget(string? subfolder) =>
        string.IsNullOrEmpty(subfolder) ? "(archive root)" : subfolder;
}
