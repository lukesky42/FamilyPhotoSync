using FamilyPhotoSync.Core.Storage;

namespace FamilyPhotoSync.Core.Options;

/// <summary>Bound from the <c>Smtp</c> section; secrets are stored encrypted.</summary>
public sealed class SmtpOptions
{
    public const string SectionName = "Smtp";

    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 587;
    public bool UseStartTls { get; set; } = true;
    public bool UseSslOnConnect { get; set; }
    public string? Username { get; set; }

    /// <summary>Bootstrap-only plain text password; encrypted on first boot.</summary>
    public string? Password { get; set; }

    public string? EncryptedPassword { get; set; }

    public string FromAddress { get; set; } = string.Empty;
    public string FromDisplayName { get; set; } = "FamilyPhotoSync";

    public List<string> ToAddresses { get; set; } = [];

    public int TimeoutSeconds { get; set; } = 30;
}

/// <summary>Bound from the <c>Digest</c> section: the daily email report and the per-sync report (spec §1).</summary>
public sealed class DigestOptions
{
    public const string SectionName = "Digest";

    /// <summary>Send the scheduled daily report at <see cref="SendHourLocal"/>.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Send a short report email after every sync (phone backup pass, staging pass that ingested files,
    /// and every manual staging run). Independent of <see cref="Enabled"/>; requires SMTP + recipients.
    /// </summary>
    public bool NotifyOnSync { get; set; } = true;

    /// <summary>Local hour of day (0-23) at which the digest is sent.</summary>
    public int SendHourLocal { get; set; } = 20;

    public string SubjectPrefix { get; set; } = "[FamilyPhotoSync]";

    public bool IncludeRecentAssets { get; set; } = true;
}

/// <summary>Policy handed to the Android clients (spec §2.2 / §1 retention rule).</summary>
public sealed class AndroidClientPolicyOptions
{
    public const string SectionName = "AndroidClientPolicy";

    /// <summary>Days a phone keeps a file after the server confirmed it. 0 disables deletion.</summary>
    public int RetentionDays { get; set; } = 14;

    /// <summary>Hour of day (local to the phone) at which the daily sync runs.</summary>
    public int PreferredSyncHour { get; set; } = 2;

    /// <summary>Maximum accepted upload body size in bytes.</summary>
    public long MaxUploadBytes { get; set; } = 8L * 1024 * 1024 * 1024;

    /// <summary>Reject uploads whose <c>X-Sha256</c> header does not match the received bytes.</summary>
    public bool RequireSha256Header { get; set; } = true;
}

/// <summary>Host level settings: database and key storage locations.</summary>
public sealed class ServerOptions
{
    public const string SectionName = "Server";

    /// <summary>
    /// Where <c>FamilyPhotoSync.db</c> lives. Must be local storage, never the SMB share
    /// (spec §2.1). Relative paths resolve against the content root.
    /// </summary>
    public string DatabaseDirectory { get; set; } = string.Empty;

    /// <summary>Data Protection key ring folder. Relative paths resolve against the content root.</summary>
    public string DataProtectionKeyDirectory { get; set; } = "data/keys";

    /// <summary>
    /// Windows DPAPI scope that protects the key ring: <c>CurrentUser</c> (default) or
    /// <c>LocalMachine</c>. Machine scope lets the same catalog+keys move between a console run
    /// and the Windows service, which usually runs as a different account.
    /// </summary>
    public string DataProtectionKeyScope { get; set; } = "CurrentUser";

    /// <summary>Base URL advertised to Android clients in QR codes. Defaults to the request base URL.</summary>
    public string? PublicBaseUrl { get; set; }
}

/// <summary>Internal tuning knobs for the atomic staging writer (spec §3.3).</summary>
public sealed class AssetStorageOptions
{
    public const string SectionName = "AssetStorage";

    public const string DefaultStagingFolderName = ".staging";

    /// <summary>
    /// Archive grouping: <c>Month</c> (default) stores files in <c>{yyyy}/{MM}/…</c>,
    /// <c>Day</c> keeps the older <c>{yyyy}/{MM}/{dd}/…</c> layout.
    /// </summary>
    public DateFolderLayout DateFolderLayout { get; set; } = DateFolderLayout.Month;

    public string StagingFolderName { get; set; } = DefaultStagingFolderName;

    /// <summary>Length of the short hash appended on file name collisions.</summary>
    public int ShortHashLength { get; set; } = 6;

    /// <summary>
    /// Escape hatch that permits non-UNC targets (unit tests, local evaluation).
    /// Production deployments must keep this <c>false</c> per spec §3.1.
    /// </summary>
    public bool AllowNonUncTargets { get; set; }
}
