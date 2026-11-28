using System.ComponentModel.DataAnnotations;
using FamilyPhotoSync.Core.Data;
using FamilyPhotoSync.Core.Options;
using FamilyPhotoSync.Core.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace FamilyPhotoSync.Server.Pages.Devices;

public sealed class NewDeviceForm
{
    [Required(ErrorMessage = "The device name is required.")]
    [StringLength(128)]
    [Display(Name = "Device name")]
    public string Name { get; set; } = string.Empty;

    [Required(ErrorMessage = "The platform label is required.")]
    [StringLength(128)]
    [Display(Name = "Platform")]
    public string PlatformLabel { get; set; } = "Android";

    [Range(0, 3650, ErrorMessage = "Use a value between 0 and 3650 days.")]
    [Display(Name = "Retention override (days)")]
    public int? RetentionDaysOverride { get; set; }
}

public sealed class DevicesIndexModel(
    IAndroidDeviceService devices,
    IQrCodeRenderer qrRenderer,
    IOptionsMonitor<ServerOptions> serverOptions,
    IOptionsMonitor<AndroidClientPolicyOptions> clientPolicy,
    IActivityLog activityLog) : PageModel
{
    [BindProperty]
    public NewDeviceForm NewDevice { get; set; } = new();

    public IReadOnlyList<AndroidDevice> Devices { get; private set; } = [];

    public int DefaultRetentionDays => clientPolicy.CurrentValue.RetentionDays;

    public int PreferredSyncHour => clientPolicy.CurrentValue.PreferredSyncHour;

    public AndroidDevice? QrDevice { get; private set; }

    public string? QrDataUrl { get; private set; }

    public string ServerUrl { get; private set; } = string.Empty;

    public async Task OnGetAsync(int? qr, CancellationToken cancellationToken)
    {
        Devices = await devices.ListAsync(cancellationToken);
        ServerUrl = ResolveServerUrl();

        if (qr is { } deviceId)
        {
            QrDevice = Devices.FirstOrDefault(d => d.Id == deviceId);
            if (QrDevice is not null)
            {
                var token = await devices.GetTokenAsync(deviceId, cancellationToken);
                if (!string.IsNullOrEmpty(token))
                {
                    var payload = devices.BuildQrPayload(QrDevice, token, ServerUrl);
                    var png = qrRenderer.RenderPng(payload);
                    QrDataUrl = $"data:image/png;base64,{Convert.ToBase64String(png)}";
                }
            }
        }
    }

    public async Task<IActionResult> OnPostCreateAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            await OnGetAsync(null, cancellationToken);
            return Page();
        }

        try
        {
            var enrollment = await devices.CreateAsync(
                NewDevice.Name,
                NewDevice.PlatformLabel,
                NewDevice.RetentionDaysOverride,
                cancellationToken);

            await activityLog.InfoAsync(
                ActivityCategories.Android,
                $"Device '{enrollment.Name}' enrolled for backups.",
                cancellationToken: cancellationToken);

            TempData["StatusMessage"] = $"Device '{enrollment.Name}' created. Scan its QR code to onboard the phone.";
            return RedirectToPage(new { qr = enrollment.DeviceId });
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            ModelState.AddModelError("NewDevice.Name", ex.Message);
            await OnGetAsync(null, cancellationToken);
            return Page();
        }
    }

    public async Task<IActionResult> OnPostRotateAsync(int id, CancellationToken cancellationToken)
    {
        var token = await devices.RotateTokenAsync(id, cancellationToken);
        if (token is null)
        {
            TempData["ErrorMessage"] = "The device no longer exists.";
            return RedirectToPage();
        }

        await activityLog.WarnAsync(
            ActivityCategories.Android,
            $"Access token rotated for device #{id}; enrol the phone again.",
            cancellationToken: cancellationToken);

        TempData["StatusMessage"] = "A new token was generated. Re-scan the QR code on the device.";
        return RedirectToPage(new { qr = id });
    }

    public async Task<IActionResult> OnPostToggleAsync(int id, CancellationToken cancellationToken)
    {
        var device = await devices.GetAsync(id, cancellationToken);
        if (device is null)
        {
            TempData["ErrorMessage"] = "The device no longer exists.";
            return RedirectToPage();
        }

        await devices.SetEnabledAsync(id, !device.IsEnabled, cancellationToken);
        TempData["StatusMessage"] = $"Device '{device.Name}' is now {(!device.IsEnabled ? "enabled" : "disabled")}.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeleteAsync(int id, CancellationToken cancellationToken)
    {
        var device = await devices.GetAsync(id, cancellationToken);
        if (device is null)
        {
            TempData["ErrorMessage"] = "The device no longer exists.";
            return RedirectToPage();
        }

        await devices.DeleteAsync(id, cancellationToken);
        await activityLog.WarnAsync(
            ActivityCategories.Android,
            $"Device '{device.Name}' removed from the backup fleet.",
            cancellationToken: cancellationToken);

        TempData["StatusMessage"] = $"Device '{device.Name}' deleted. Archived files are untouched.";
        return RedirectToPage();
    }

    private string ResolveServerUrl()
    {
        var configured = serverOptions.CurrentValue.PublicBaseUrl;
        return string.IsNullOrWhiteSpace(configured)
            ? $"{Request.Scheme}://{Request.Host}"
            : configured.TrimEnd('/');
    }
}
