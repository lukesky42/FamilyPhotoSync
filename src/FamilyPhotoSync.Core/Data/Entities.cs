namespace FamilyPhotoSync.Core.Data;

public enum MediaKind
{
    Photo = 0,
    Video = 1
}

/// <summary>Where the capture date used for the folder layout came from (spec §3.2).</summary>
public enum CaptureDateSource
{
    Exif = 0,
    ClientProvided = 1,
    FileCreated = 2,
    FileModified = 3,
    Unknown = 4
}

public enum IngestOrigin
{
    AndroidUpload = 0,
    StagingIngest = 1
}

public enum PostIngestAction
{
    KeepSource = 0,
    DeleteSource = 1
}

/// <summary>A committed asset recorded in the SQLite catalog (spec §3.3).</summary>
public sealed class SyncedAsset
{
    public long Id { get; set; }

    /// <summary>Lower-case hex SHA-256 of the stored bytes.</summary>
    public string Sha256Hash { get; set; } = string.Empty;

    /// <summary>Device or source label used as the leaf folder name.</summary>
    public string SourceLabel { get; set; } = string.Empty;

    public string OriginalFileName { get; set; } = string.Empty;

    /// <summary>File name actually written (differs from <see cref="OriginalFileName"/> on collisions).</summary>
    public string StoredFileName { get; set; } = string.Empty;

    /// <summary>Relative path using forward slashes: <c>2026/11/28/LucaPhone/IMG_1.jpg</c>.</summary>
    public string RelativePath { get; set; } = string.Empty;

    public string FullPath { get; set; } = string.Empty;

    public long SizeBytes { get; set; }

    public MediaKind MediaKind { get; set; }

    /// <summary>Wall-clock capture time, used verbatim for the <c>{YYYY}/{MM}/{DD}</c> folders.</summary>
    public DateTime CapturedAtLocal { get; set; }

    public CaptureDateSource CaptureDateSource { get; set; }

    public IngestOrigin Origin { get; set; }

    public int? DeviceId { get; set; }

    public int? StagingMappingId { get; set; }

    public DateTime SyncedAtUtc { get; set; }
}

/// <summary>How often a phone runs the automatic backup.</summary>
public enum ScheduleFrequency
{
    Daily = 0,
    Weekly = 1
}

/// <summary>An Android phone enrolled through the Web Admin UI QR onboarding flow.</summary>
public sealed class AndroidDevice
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string PlatformLabel { get; set; } = string.Empty;

    /// <summary>Data Protection ciphertext of the client token; shown as a QR code in the UI.</summary>
    public string ProtectedToken { get; set; } = string.Empty;

    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// Folder under the date folders. <c>null</c> uses <see cref="Name"/>; empty stores files directly
    /// under <c>{yyyy}/{MM}</c>; nested values such as <c>Family/Luca</c> are allowed.
    /// </summary>
    public string? TargetSubfolder { get; set; }

    /// <summary>
    /// Optional full archive root for this device, e.g. <c>\\NAS\Photos\Luca</c>. <c>null</c> or empty
    /// uses the global <c>NasSmbPolicy</c> share root. Files land in
    /// <c>{TargetNasRoot}\{yyyy}\{MM}\{TargetSubfolder}</c>.
    /// </summary>
    public string? TargetNasRoot { get; set; }

    /// <summary>Optional per-device override of <c>AndroidClientPolicy:RetentionDays</c>.</summary>
    public int? RetentionDaysOverride { get; set; }

    /// <summary>Whether the phone should run the automatic backup at all.</summary>
    public bool ScheduleEnabled { get; set; }

    public ScheduleFrequency ScheduleFrequency { get; set; } = ScheduleFrequency.Daily;

    public int ScheduleHour { get; set; } = 2;

    public int ScheduleMinute { get; set; }

    /// <summary><see cref="System.DayOfWeek"/> value used when <see cref="ScheduleFrequency"/> is weekly.</summary>
    public int ScheduleDayOfWeek { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime? LastSeenUtc { get; set; }

    public DateTime? LastUploadUtc { get; set; }
}

/// <summary>A monitored desktop folder routed to the NAS (spec §4.1).</summary>
public sealed class StagingMapping
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string SourceLocalPath { get; set; } = string.Empty;

    public string TargetNasRoot { get; set; } = string.Empty;

    public string TargetDeviceLabel { get; set; } = string.Empty;

    /// <summary>
    /// Optional archive subfolder. <c>null</c> uses <see cref="TargetDeviceLabel"/> and empty stores
    /// files directly under the date folder.
    /// </summary>
    public string? TargetSubfolder { get; set; }

    /// <summary>Minimum age in days before successfully ingested source files may be deleted.</summary>
    public int SourceKeepDays { get; set; }

    public bool IncludeSubdirectories { get; set; } = true;

    public PostIngestAction PostIngestAction { get; set; } = PostIngestAction.KeepSource;

    public bool IsEnabled { get; set; } = true;

    public DateTime CreatedUtc { get; set; }

    public DateTime? LastRunUtc { get; set; }

    public string? LastError { get; set; }

    public int TotalFilesIngested { get; set; }
}

/// <summary>
/// Fingerprint of a source file already processed for a mapping. Keeps <c>KeepSource</c>
/// mappings from re-hashing the same files on every poll.
/// </summary>
public sealed class StagingLedgerEntry
{
    public long Id { get; set; }

    public int StagingMappingId { get; set; }

    public string SourcePath { get; set; } = string.Empty;

    public long SizeBytes { get; set; }

    public DateTime LastWriteUtc { get; set; }

    public DateTime ProcessedUtc { get; set; }

    /// <summary><c>Stored</c> or <c>Duplicate</c>.</summary>
    public string Outcome { get; set; } = string.Empty;
}

public sealed class IngestLogEntry
{
    public long Id { get; set; }

    public DateTime TimestampUtc { get; set; }

    /// <summary><c>Information</c>, <c>Warning</c> or <c>Error</c>.</summary>
    public string Level { get; set; } = "Information";

    /// <summary><c>Staging</c>, <c>Android</c>, <c>Nas</c>, <c>Digest</c> or <c>System</c>.</summary>
    public string Category { get; set; } = "System";

    public string Message { get; set; } = string.Empty;

    public string? Detail { get; set; }
}

/// <summary>Key/value store for UI-managed settings (encrypted secrets included).</summary>
public sealed class AppSetting
{
    public string Key { get; set; } = string.Empty;

    public string Value { get; set; } = string.Empty;

    public DateTime UpdatedUtc { get; set; }
}
