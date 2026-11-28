using System.ComponentModel.DataAnnotations;
using FamilyPhotoSync.Core.Options;
using FamilyPhotoSync.Core.Services;
using FamilyPhotoSync.Core.Storage;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;

namespace FamilyPhotoSync.Server.Pages.Settings;

public sealed class NasSettingsForm
{
    [Required(ErrorMessage = "The NAS host is required.")]
    [Display(Name = "Host")]
    public string Host { get; set; } = string.Empty;

    [Required(ErrorMessage = "The share name is required.")]
    [Display(Name = "Share name")]
    public string ShareName { get; set; } = string.Empty;

    [Display(Name = "Domain / workgroup")]
    public string? Domain { get; set; }

    [Required(ErrorMessage = "The username is required.")]
    [Display(Name = "Username")]
    public string Username { get; set; } = string.Empty;

    [Display(Name = "New password")]
    public string? NewPassword { get; set; }

    [Display(Name = "Remove the stored password")]
    public bool ClearPassword { get; set; }

    [Display(Name = "Reconnect automatically on failure")]
    public bool ReconnectOnFailure { get; set; } = true;

    [Range(1, 1440)]
    [Display(Name = "Health check interval (minutes)")]
    public int HealthCheckIntervalMinutes { get; set; } = 15;
}

public sealed class SmtpSettingsForm
{
    [Display(Name = "SMTP host")]
    public string Host { get; set; } = string.Empty;

    [Range(1, 65535)]
    [Display(Name = "Port")]
    public int Port { get; set; } = 587;

    [Display(Name = "STARTTLS")]
    public bool UseStartTls { get; set; } = true;

    [Display(Name = "SSL on connect (implicit TLS)")]
    public bool UseSslOnConnect { get; set; }

    [Display(Name = "Username")]
    public string Username { get; set; } = string.Empty;

    [Display(Name = "New password")]
    public string? NewPassword { get; set; }

    [Display(Name = "Remove the stored password")]
    public bool ClearPassword { get; set; }

    [Display(Name = "From address")]
    public string FromAddress { get; set; } = string.Empty;

    [Display(Name = "From display name")]
    public string FromDisplayName { get; set; } = "FamilyPhotoSync";

    [Display(Name = "Recipients")]
    public string ToAddresses { get; set; } = string.Empty;
}

public sealed class SettingsIndexModel(
    INasSettingsProvider nasSettings,
    ISmtpSettingsProvider smtpSettings,
    INasMonitorService nasMonitor,
    IDigestService digestService,
    IOptionsMonitor<AssetStorageOptions> storageOptions,
    IOptionsMonitor<StagingIngestOptions> stagingOptions,
    IOptionsMonitor<DigestOptions> digestOptions,
    IOptionsMonitor<AndroidClientPolicyOptions> clientPolicy,
    IOptionsMonitor<ServerOptions> serverOptions,
    IActivityLog activityLog) : PageModel
{
    [BindProperty]
    public NasSettingsForm Nas { get; set; } = new();

    [BindProperty]
    public SmtpSettingsForm Smtp { get; set; } = new();

    public bool NasHasPassword { get; private set; }

    public bool SmtpHasPassword { get; private set; }

    public string ShareRoot { get; private set; } = string.Empty;

    public string? NasValidationError { get; private set; }

    public string MaskedSecret => Core.Security.SecretMask.Masked;

    public StagingIngestOptions Staging => stagingOptions.CurrentValue;

    public DigestOptions Digest => digestOptions.CurrentValue;

    public AndroidClientPolicyOptions ClientPolicy => clientPolicy.CurrentValue;

    public ServerOptions Server => serverOptions.CurrentValue;

    public bool AllowNonUncTargets => storageOptions.CurrentValue.AllowNonUncTargets;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        await LoadAsync(cancellationToken);
    }

    public async Task<IActionResult> OnPostSaveNasAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            await LoadAsync(cancellationToken);
            return Page();
        }

        await nasSettings.SaveAsync(
            new NasSettingsUpdate(
                Nas.Host,
                Nas.ShareName,
                Nas.Domain,
                Nas.Username,
                Nas.NewPassword,
                Nas.ClearPassword,
                Nas.ReconnectOnFailure,
                Nas.HealthCheckIntervalMinutes),
            cancellationToken);

        await activityLog.InfoAsync(
            ActivityCategories.Nas,
            "NAS connection settings updated from the Web Admin UI.",
            cancellationToken: cancellationToken);

        TempData["StatusMessage"] = "NAS settings saved.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostTestNasAsync(CancellationToken cancellationToken)
    {
        var snapshot = await nasMonitor.CheckAsync(cancellationToken);

        TempData[snapshot.Connected ? "StatusMessage" : "ErrorMessage"] = snapshot.Connected
            ? $"Connected to {snapshot.ShareRoot} and the share is writable."
            : $"Connection test failed: {snapshot.Error}";

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostSaveSmtpAsync(CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(Smtp.FromAddress) && !new EmailAddressAttribute().IsValid(Smtp.FromAddress))
        {
            ModelState.AddModelError("Smtp.FromAddress", "Enter a valid e-mail address.");
        }

        if (!ModelState.IsValid)
        {
            await LoadAsync(cancellationToken);
            return Page();
        }

        await smtpSettings.SaveAsync(
            new SmtpSettingsUpdate(
                Smtp.Host,
                Smtp.Port,
                Smtp.UseStartTls,
                Smtp.UseSslOnConnect,
                Smtp.Username,
                Smtp.NewPassword,
                Smtp.ClearPassword,
                Smtp.FromAddress,
                Smtp.FromDisplayName,
                Smtp.ToAddresses),
            cancellationToken);

        TempData["StatusMessage"] = "SMTP settings saved.";
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostTestSmtpAsync(CancellationToken cancellationToken)
    {
        try
        {
            await digestService.SendTestAsync(cancellationToken);
            TempData["StatusMessage"] = "Test message sent.";
        }
        catch (Exception ex)
        {
            // MailKit messages never contain the password; they describe the server response.
            TempData["ErrorMessage"] = $"Test message failed: {ex.Message}";
        }

        return RedirectToPage();
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        var nasView = await nasSettings.GetViewAsync(cancellationToken);
        NasHasPassword = nasView.HasPassword;
        ShareRoot = nasView.ShareRoot;
        NasValidationError = nasView.ValidationError;

        Nas = new NasSettingsForm
        {
            Host = nasView.Host,
            ShareName = nasView.ShareName,
            Domain = nasView.Domain,
            Username = nasView.Username,
            ReconnectOnFailure = nasView.ReconnectOnFailure,
            HealthCheckIntervalMinutes = nasView.HealthCheckIntervalMinutes
        };

        var smtpView = await smtpSettings.GetViewAsync(cancellationToken);
        SmtpHasPassword = smtpView.HasPassword;

        Smtp = new SmtpSettingsForm
        {
            Host = smtpView.Host,
            Port = smtpView.Port,
            UseStartTls = smtpView.UseStartTls,
            UseSslOnConnect = smtpView.UseSslOnConnect,
            Username = smtpView.Username,
            FromAddress = smtpView.FromAddress,
            FromDisplayName = smtpView.FromDisplayName,
            ToAddresses = smtpView.ToAddresses
        };
    }
}
