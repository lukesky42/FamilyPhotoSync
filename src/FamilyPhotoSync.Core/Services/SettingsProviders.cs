using FamilyPhotoSync.Core.Options;
using FamilyPhotoSync.Core.Security;
using FamilyPhotoSync.Core.Smb;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FamilyPhotoSync.Core.Services;

public static class SettingKeys
{
    public const string NasHost = "NasSmb.Host";
    public const string NasShareName = "NasSmb.ShareName";
    public const string NasDomain = "NasSmb.Domain";
    public const string NasLocalMountPath = "NasSmb.LocalMountPath";
    public const string NasUsername = "NasSmb.Username";
    public const string NasPasswordProtected = "NasSmb.PasswordProtected";
    public const string NasReconnectOnFailure = "NasSmb.ReconnectOnFailure";
    public const string NasHealthCheckInterval = "NasSmb.HealthCheckIntervalMinutes";

    public const string SmtpHost = "Smtp.Host";
    public const string SmtpPort = "Smtp.Port";
    public const string SmtpUseStartTls = "Smtp.UseStartTls";
    public const string SmtpUseSslOnConnect = "Smtp.UseSslOnConnect";
    public const string SmtpUsername = "Smtp.Username";
    public const string SmtpPasswordProtected = "Smtp.PasswordProtected";
    public const string SmtpFromAddress = "Smtp.FromAddress";
    public const string SmtpFromDisplayName = "Smtp.FromDisplayName";
    public const string SmtpToAddresses = "Smtp.ToAddresses";

    /// <summary>Base URL written into onboarding QR codes (optional; empty = derive from the request).</summary>
    public const string ServerPublicBaseUrl = "Server.PublicBaseUrl";
}

/// <summary>Masked view model of the NAS settings for the Web Admin UI.</summary>
public sealed record NasSettingsView(
    string Host,
    string ShareName,
    string? Domain,
    string Username,
    bool HasPassword,
    bool ReconnectOnFailure,
    int HealthCheckIntervalMinutes,
    string ShareRoot,
    string? ValidationError,
    string? LocalMountPath = null);

public sealed record NasSettingsUpdate(
    string Host,
    string ShareName,
    string? Domain,
    string Username,
    string? NewPassword,
    bool ClearPassword,
    bool ReconnectOnFailure,
    int HealthCheckIntervalMinutes,
    string? LocalMountPath = null);

public interface INasSettingsProvider
{
    Task<SmbConnectionSettings> GetConnectionSettingsAsync(CancellationToken cancellationToken = default);

    Task<NasSettingsView> GetViewAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(NasSettingsUpdate update, CancellationToken cancellationToken = default);

    /// <summary>
    /// Encrypts the bootstrap plain-text password found in <c>appsettings.json</c> on first boot
    /// so the plain value is never used again (spec §3.1).
    /// </summary>
    Task InitializeAsync(CancellationToken cancellationToken = default);
}

public sealed class NasSettingsProvider(
    IAppSettingsStore store,
    ISecretProtector protector,
    IOptionsMonitor<NasSmbPolicyOptions> options,
    ILogger<NasSettingsProvider> logger) : INasSettingsProvider
{
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var values = await store.GetManyAsync(
            [SettingKeys.NasPasswordProtected, SettingKeys.NasHost, SettingKeys.NasShareName],
            cancellationToken).ConfigureAwait(false);

        if (values[SettingKeys.NasPasswordProtected] is not null)
        {
            return;
        }

        var bootstrap = options.CurrentValue;
        var plain = bootstrap.Password;

        if (string.IsNullOrWhiteSpace(plain) && string.IsNullOrWhiteSpace(bootstrap.EncryptedPassword))
        {
            return;
        }

        var protectedValue = string.IsNullOrWhiteSpace(plain)
            ? bootstrap.EncryptedPassword!
            : protector.Protect(plain.Trim());

        await store.SetAsync(SettingKeys.NasPasswordProtected, protectedValue, cancellationToken).ConfigureAwait(false);

        logger.LogInformation(
            "NAS password for share {ShareRoot} migrated to Data Protection storage.",
            Storage.NasPath.BuildShareRoot(bootstrap.Host, bootstrap.ShareName));
    }

    public async Task<SmbConnectionSettings> GetConnectionSettingsAsync(CancellationToken cancellationToken = default)
    {
        var defaults = options.CurrentValue;
        var values = await store.GetManyAsync(
            [
                SettingKeys.NasHost, SettingKeys.NasShareName, SettingKeys.NasDomain, SettingKeys.NasUsername,
                SettingKeys.NasPasswordProtected, SettingKeys.NasReconnectOnFailure, SettingKeys.NasHealthCheckInterval,
                SettingKeys.NasLocalMountPath
            ],
            cancellationToken).ConfigureAwait(false);

        var password = string.Empty;
        var protectedPassword = values[SettingKeys.NasPasswordProtected];
        if (!string.IsNullOrWhiteSpace(protectedPassword) && !protector.TryUnprotect(protectedPassword, out password))
        {
            logger.LogError("The stored NAS password could not be decrypted. Re-enter it in the Web Admin UI.");
            password = string.Empty;
        }

        var localMount = values[SettingKeys.NasLocalMountPath] ?? defaults.LocalMountPath;

        return new SmbConnectionSettings(
            values[SettingKeys.NasHost] ?? defaults.Host,
            values[SettingKeys.NasShareName] ?? defaults.ShareName,
            values[SettingKeys.NasDomain] ?? defaults.Domain,
            values[SettingKeys.NasUsername] ?? defaults.Username,
            password,
            ParseBool(values[SettingKeys.NasReconnectOnFailure], defaults.ReconnectOnFailure),
            string.IsNullOrWhiteSpace(localMount) ? null : localMount.Trim());
    }

    public async Task<NasSettingsView> GetViewAsync(CancellationToken cancellationToken = default)
    {
        var connection = await GetConnectionSettingsAsync(cancellationToken).ConfigureAwait(false);
        var intervalRaw = await store.GetAsync(SettingKeys.NasHealthCheckInterval, cancellationToken).ConfigureAwait(false);
        var interval = ParseInt(intervalRaw, options.CurrentValue.HealthCheckIntervalMinutes);

        var validationError = !connection.IsConfigured
            ? "The NAS share is not configured."
            : string.IsNullOrWhiteSpace(connection.LocalMountPath)
                ? Storage.NasPath.GetValidationError(connection.ShareRoot)
                : Path.IsPathFullyQualified(connection.LocalMountPath)
                    ? null
                    : "The local mount path must be an absolute path.";

        return new NasSettingsView(
            connection.Host,
            connection.ShareName,
            connection.Domain,
            connection.Username,
            connection.HasPassword,
            connection.ReconnectOnFailure,
            interval,
            connection.IsConfigured ? connection.ShareRoot : string.Empty,
            validationError,
            connection.LocalMountPath);
    }

    public async Task SaveAsync(NasSettingsUpdate update, CancellationToken cancellationToken = default)
    {
        var values = new Dictionary<string, string?>
        {
            [SettingKeys.NasHost] = update.Host.Trim(),
            [SettingKeys.NasShareName] = update.ShareName.Trim().Trim('\\'),
            [SettingKeys.NasDomain] = string.IsNullOrWhiteSpace(update.Domain) ? null : update.Domain.Trim(),
            [SettingKeys.NasUsername] = update.Username.Trim(),
            [SettingKeys.NasReconnectOnFailure] = update.ReconnectOnFailure ? "true" : "false",
            [SettingKeys.NasHealthCheckInterval] = Math.Clamp(update.HealthCheckIntervalMinutes, 1, 1440).ToString(),
            [SettingKeys.NasLocalMountPath] = string.IsNullOrWhiteSpace(update.LocalMountPath) ? null : update.LocalMountPath.Trim()
        };

        if (update.ClearPassword)
        {
            values[SettingKeys.NasPasswordProtected] = null;
        }
        else if (!string.IsNullOrEmpty(update.NewPassword))
        {
            values[SettingKeys.NasPasswordProtected] = protector.Protect(update.NewPassword);
        }

        await store.SetManyAsync(values, cancellationToken).ConfigureAwait(false);
    }

    private static bool ParseBool(string? value, bool fallback) =>
        bool.TryParse(value, out var parsed) ? parsed : fallback;

    private static int ParseInt(string? value, int fallback) =>
        int.TryParse(value, out var parsed) ? parsed : fallback;
}

/// <summary>Masked view model of the SMTP settings for the Web Admin UI.</summary>
public sealed record SmtpSettingsView(
    string Host,
    int Port,
    bool UseStartTls,
    bool UseSslOnConnect,
    string Username,
    bool HasPassword,
    string FromAddress,
    string FromDisplayName,
    string ToAddresses);

public interface ISmtpSettingsProvider
{
    Task<SmtpOptions> GetOptionsAsync(CancellationToken cancellationToken = default);

    Task<SmtpSettingsView> GetViewAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(SmtpSettingsUpdate update, CancellationToken cancellationToken = default);

    Task InitializeAsync(CancellationToken cancellationToken = default);
}

public sealed record SmtpSettingsUpdate(
    string? Host,
    int Port,
    bool UseStartTls,
    bool UseSslOnConnect,
    string? Username,
    string? NewPassword,
    bool ClearPassword,
    string? FromAddress,
    string? FromDisplayName,
    string? ToAddresses);

public sealed class SmtpSettingsProvider(
    IAppSettingsStore store,
    ISecretProtector protector,
    IOptionsMonitor<SmtpOptions> options,
    ILogger<SmtpSettingsProvider> logger) : ISmtpSettingsProvider
{
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var stored = await store.GetAsync(SettingKeys.SmtpPasswordProtected, cancellationToken).ConfigureAwait(false);
        if (stored is not null)
        {
            return;
        }

        var bootstrap = options.CurrentValue;
        if (string.IsNullOrWhiteSpace(bootstrap.Password) && string.IsNullOrWhiteSpace(bootstrap.EncryptedPassword))
        {
            return;
        }

        var protectedValue = string.IsNullOrWhiteSpace(bootstrap.Password)
            ? bootstrap.EncryptedPassword!
            : protector.Protect(bootstrap.Password.Trim());

        await store.SetAsync(SettingKeys.SmtpPasswordProtected, protectedValue, cancellationToken).ConfigureAwait(false);
        logger.LogInformation("SMTP password migrated to Data Protection storage.");
    }

    public async Task<SmtpOptions> GetOptionsAsync(CancellationToken cancellationToken = default)
    {
        var defaults = options.CurrentValue;
        var values = await store.GetManyAsync(
            [
                SettingKeys.SmtpHost, SettingKeys.SmtpPort, SettingKeys.SmtpUseStartTls, SettingKeys.SmtpUseSslOnConnect,
                SettingKeys.SmtpUsername, SettingKeys.SmtpPasswordProtected, SettingKeys.SmtpFromAddress,
                SettingKeys.SmtpFromDisplayName, SettingKeys.SmtpToAddresses
            ],
            cancellationToken).ConfigureAwait(false);

        var password = string.Empty;
        var protectedPassword = values[SettingKeys.SmtpPasswordProtected];
        if (!string.IsNullOrWhiteSpace(protectedPassword) && !protector.TryUnprotect(protectedPassword, out password))
        {
            logger.LogError("The stored SMTP password could not be decrypted. Re-enter it in the Web Admin UI.");
            password = string.Empty;
        }

        var recipientsRaw = values[SettingKeys.SmtpToAddresses];
        var recipients = string.IsNullOrWhiteSpace(recipientsRaw)
            ? defaults.ToAddresses
            : recipientsRaw
                .Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();

        return new SmtpOptions
        {
            Host = values[SettingKeys.SmtpHost] ?? defaults.Host,
            Port = int.TryParse(values[SettingKeys.SmtpPort], out var port) ? port : defaults.Port,
            UseStartTls = bool.TryParse(values[SettingKeys.SmtpUseStartTls], out var startTls) ? startTls : defaults.UseStartTls,
            UseSslOnConnect = bool.TryParse(values[SettingKeys.SmtpUseSslOnConnect], out var ssl) ? ssl : defaults.UseSslOnConnect,
            Username = values[SettingKeys.SmtpUsername] ?? defaults.Username,
            Password = password,
            FromAddress = values[SettingKeys.SmtpFromAddress] ?? defaults.FromAddress,
            FromDisplayName = values[SettingKeys.SmtpFromDisplayName] ?? defaults.FromDisplayName,
            ToAddresses = recipients,
            TimeoutSeconds = defaults.TimeoutSeconds
        };
    }

    public async Task<SmtpSettingsView> GetViewAsync(CancellationToken cancellationToken = default)
    {
        var optionsValue = await GetOptionsAsync(cancellationToken).ConfigureAwait(false);

        return new SmtpSettingsView(
            optionsValue.Host,
            optionsValue.Port,
            optionsValue.UseStartTls,
            optionsValue.UseSslOnConnect,
            optionsValue.Username ?? string.Empty,
            !string.IsNullOrEmpty(optionsValue.Password),
            optionsValue.FromAddress,
            optionsValue.FromDisplayName,
            string.Join("; ", optionsValue.ToAddresses));
    }

    public async Task SaveAsync(SmtpSettingsUpdate update, CancellationToken cancellationToken = default)
    {
        var values = new Dictionary<string, string?>
        {
            [SettingKeys.SmtpHost] = (update.Host ?? string.Empty).Trim(),
            [SettingKeys.SmtpPort] = Math.Clamp(update.Port, 1, 65535).ToString(),
            [SettingKeys.SmtpUseStartTls] = update.UseStartTls ? "true" : "false",
            [SettingKeys.SmtpUseSslOnConnect] = update.UseSslOnConnect ? "true" : "false",
            [SettingKeys.SmtpUsername] = string.IsNullOrWhiteSpace(update.Username) ? null : update.Username.Trim(),
            [SettingKeys.SmtpFromAddress] = (update.FromAddress ?? string.Empty).Trim(),
            [SettingKeys.SmtpFromDisplayName] = string.IsNullOrWhiteSpace(update.FromDisplayName)
                ? "FamilyPhotoSync"
                : update.FromDisplayName.Trim(),
            [SettingKeys.SmtpToAddresses] = string.Join(';',
                (update.ToAddresses ?? string.Empty).Split([';', ',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        };

        if (update.ClearPassword)
        {
            values[SettingKeys.SmtpPasswordProtected] = null;
        }
        else if (!string.IsNullOrEmpty(update.NewPassword))
        {
            values[SettingKeys.SmtpPasswordProtected] = protector.Protect(update.NewPassword);
        }

        await store.SetManyAsync(values, cancellationToken).ConfigureAwait(false);
    }
}
