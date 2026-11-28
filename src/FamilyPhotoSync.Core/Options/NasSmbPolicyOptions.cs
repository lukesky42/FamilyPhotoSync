namespace FamilyPhotoSync.Core.Options;

/// <summary>
/// Bound from the <c>NasSmbPolicy</c> configuration section (spec §3.1).
/// Values persisted through the Web Admin UI are stored in the SQLite settings table
/// and override the values found here.
/// </summary>
public sealed class NasSmbPolicyOptions
{
    public const string SectionName = "NasSmbPolicy";

    /// <summary>NAS IP address or hostname, e.g. <c>192.168.1.50</c>.</summary>
    public string Host { get; set; } = string.Empty;

    /// <summary>SMB share name, e.g. <c>FamilyPhotos</c>.</summary>
    public string ShareName { get; set; } = string.Empty;

    /// <summary>Optional workgroup or domain.</summary>
    public string? Domain { get; set; }

    /// <summary>
    /// Optional local path (e.g. a Linux <c>cifs</c> mount) used instead of the UNC share root.
    /// Use with <c>AssetStorage:AllowNonUncTargets = true</c>.
    /// </summary>
    public string? LocalMountPath { get; set; }

    /// <summary>Dedicated NAS service account.</summary>
    public string Username { get; set; } = string.Empty;

    /// <summary>
    /// Bootstrap-only plain text password. On startup it is encrypted with
    /// ASP.NET Core Data Protection and cleared from further use.
    /// </summary>
    public string? Password { get; set; }

    /// <summary>Bootstrap-only pre-encrypted password (alternative to <see cref="Password"/>).</summary>
    public string? EncryptedPassword { get; set; }

    /// <summary>Tear down stale sessions and re-authenticate automatically.</summary>
    public bool ReconnectOnFailure { get; set; } = true;

    /// <summary>Interval of the NAS health probe.</summary>
    public int HealthCheckIntervalMinutes { get; set; } = 15;
}
