using System.ComponentModel.DataAnnotations;
using FamilyPhotoSync.Core.Options;
using FamilyPhotoSync.Core.Services;
using FamilyPhotoSync.Core.Storage;
using FamilyPhotoSync.Server.Infrastructure;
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

    [Display(Name = "Local mount path (optional)")]
    [StringLength(1024)]
    public string? LocalMountPath { get; set; }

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
    public string? Host { get; set; }

    [Range(1, 65535)]
    [Display(Name = "Port")]
    public int Port { get; set; } = 587;

    [Display(Name = "STARTTLS")]
    public bool UseStartTls { get; set; } = true;

    [Display(Name = "SSL on connect (implicit TLS)")]
    public bool UseSslOnConnect { get; set; }

    [Display(Name = "Username")]
    public string? Username { get; set; }

    [Display(Name = "New password")]
    public string? NewPassword { get; set; }

    [Display(Name = "Remove the stored password")]
    public bool ClearPassword { get; set; }

    [Display(Name = "From address")]
    public string? FromAddress { get; set; }

    [Display(Name = "From display name")]
    public string? FromDisplayName { get; set; }

    [Display(Name = "Recipients")]
    public string? ToAddresses { get; set; }
}

public sealed class ServerUrlForm
{
    [Display(Name = "Public base URL (used in QR codes)")]
    public string? Url { get; set; }
}

public sealed class SettingsIndexModel(
    INasSettingsProvider nasSettings,
    ISmtpSettingsProvider smtpSettings,
    IServerUrlSettingsProvider serverUrls,
    INasMonitorService nasMonitor,
    IDigestService digestService,
    IOptionsMonitor<AssetStorageOptions> storageOptions,
    IOptionsMonitor<StagingIngestOptions> stagingOptions,
    IOptionsMonitor<DigestOptions> digestOptions,
    IOptionsMonitor<AndroidClientPolicyOptions> clientPolicy,
    IOptionsMonitor<ServerOptions> serverOptions,
    IConfiguration configuration,
    IActivityLog activityLog) : PageModel
{
    // Not [BindProperty]: each handler binds only its own form, so a SMTP post can never be
    // rejected by an empty NAS form (and vice versa).
    public NasSettingsForm Nas { get; set; } = new();

    public SmtpSettingsForm Smtp { get; set; } = new();

    public ServerUrlForm ServerUrl { get; set; } = new();

    public bool NasHasPassword { get; private set; }

    public bool SmtpHasPassword { get; private set; }

    public string ShareRoot { get; private set; } = string.Empty;

    public string? NasValidationError { get; private set; }

    /// <summary>Address currently written into onboarding QR codes.</summary>
    public string EffectiveServerUrl { get; private set; } = string.Empty;

    public bool EffectiveServerUrlIsLoopback { get; private set; }

    public IReadOnlyList<string> SuggestedServerUrls { get; private set; } = [];

    /// <summary>Where Kestrel listens (shown for reference, changed in appsettings.json).</summary>
    public string ListenUrl { get; private set; } = string.Empty;

    public string MaskedSecret => Core.Security.SecretMask.Masked;

    public StagingIngestOptions Staging => stagingOptions.CurrentValue;

    public DigestOptions Digest => digestOptions.CurrentValue;

    public AndroidClientPolicyOptions ClientPolicy => clientPolicy.CurrentValue;

    public ServerOptions Server => serverOptions.CurrentValue;

    public bool AllowNonUncTargets => storageOptions.CurrentValue.AllowNonUncTargets;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        await LoadNasAsync(cancellationToken, fillForm: true);
        await LoadSmtpAsync(cancellationToken, fillForm: true);
        await LoadServerUrlAsync(cancellationToken, fillForm: true);
    }

    public async Task<IActionResult> OnPostSaveServerUrlAsync(CancellationToken cancellationToken)
    {
        ServerUrl = new ServerUrlForm();
        await TryUpdateModelAsync(ServerUrl, nameof(ServerUrl));

        var normalised = ServerUrlSettingsProvider.Normalize(ServerUrl.Url);
        if (normalised is not null &&
            (!Uri.TryCreate(normalised, UriKind.Absolute, out var uri) ||
             (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)))
        {
            ModelState.AddModelError(
                "ServerUrl.Url",
                "Enter an absolute http(s) URL, for example http://192.168.1.50:5080 (or leave it empty).");
        }

        if (!ModelState.IsValid)
        {
            await LoadNasAsync(cancellationToken, fillForm: true);
            await LoadSmtpAsync(cancellationToken, fillForm: true);
            await LoadServerUrlAsync(cancellationToken, fillForm: false);
            return Page();
        }

        await serverUrls.SavePublicBaseUrlAsync(normalised, cancellationToken);

        TempData["StatusMessage"] = normalised is null
            ? "QR codes now use the address you open the UI with."
            : $"QR codes now advertise {normalised}.";

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostSaveNasAsync(CancellationToken cancellationToken)
    {
        Nas = new NasSettingsForm();
        await TryUpdateModelAsync(Nas, nameof(Nas));

        if (!ModelState.IsValid)
        {
            await LoadNasAsync(cancellationToken, fillForm: false);
            await LoadSmtpAsync(cancellationToken, fillForm: true);
            await LoadServerUrlAsync(cancellationToken, fillForm: true);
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
                Nas.HealthCheckIntervalMinutes,
                Nas.LocalMountPath),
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
        Smtp = new SmtpSettingsForm();
        await TryUpdateModelAsync(Smtp, nameof(Smtp));

        if (!string.IsNullOrWhiteSpace(Smtp.FromAddress) && !new EmailAddressAttribute().IsValid(Smtp.FromAddress))
        {
            ModelState.AddModelError("Smtp.FromAddress", "Enter a valid e-mail address.");
        }

        if (!ModelState.IsValid)
        {
            await LoadNasAsync(cancellationToken, fillForm: true);
            await LoadSmtpAsync(cancellationToken, fillForm: false);
            await LoadServerUrlAsync(cancellationToken, fillForm: true);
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

    private async Task LoadServerUrlAsync(CancellationToken cancellationToken, bool fillForm)
    {
        var fromDatabase = await serverUrls.GetPublicBaseUrlAsync(cancellationToken);
        var fromConfiguration = ServerUrlSettingsProvider.Normalize(serverOptions.CurrentValue.PublicBaseUrl);

        ListenUrl = configuration["Kestrel:Endpoints:Http:Url"] ?? "http://0.0.0.0:5080";

        var effective = fromDatabase ?? fromConfiguration ?? $"{Request.Scheme}://{Request.Host}";
        EffectiveServerUrl = effective;
        EffectiveServerUrlIsLoopback = LocalNetwork.IsLoopback(effective);

        SuggestedServerUrls = EffectiveServerUrlIsLoopback
            ? LocalNetwork.GetLanBaseUrls(Uri.TryCreate(effective, UriKind.Absolute, out var uri) && uri.Port > 0 ? uri.Port : 5080)
            : [];

        if (!fillForm)
        {
            return;
        }

        ServerUrl = new ServerUrlForm { Url = fromDatabase };
    }

    private async Task LoadNasAsync(CancellationToken cancellationToken, bool fillForm)
    {
        var nasView = await nasSettings.GetViewAsync(cancellationToken);
        NasHasPassword = nasView.HasPassword;
        ShareRoot = nasView.ShareRoot;
        NasValidationError = nasView.ValidationError;

        if (!fillForm)
        {
            return;
        }

        Nas = new NasSettingsForm
        {
            Host = nasView.Host,
            ShareName = nasView.ShareName,
            Domain = nasView.Domain,
            Username = nasView.Username,
            LocalMountPath = nasView.LocalMountPath,
            ReconnectOnFailure = nasView.ReconnectOnFailure,
            HealthCheckIntervalMinutes = nasView.HealthCheckIntervalMinutes
        };
    }

    private async Task LoadSmtpAsync(CancellationToken cancellationToken, bool fillForm)
    {
        var smtpView = await smtpSettings.GetViewAsync(cancellationToken);
        SmtpHasPassword = smtpView.HasPassword;

        if (!fillForm)
        {
            return;
        }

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
