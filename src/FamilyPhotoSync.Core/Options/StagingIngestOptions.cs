namespace FamilyPhotoSync.Core.Options;

/// <summary>
/// Bound from the <c>StagingIngest</c> configuration section (spec §4.1).
/// The mapping list seeds the SQLite catalog on first boot; afterwards mappings
/// are managed from the Web Admin UI.
/// </summary>
public sealed class StagingIngestOptions
{
    public const string SectionName = "StagingIngest";

    public static readonly string[] DefaultAllowedExtensions =
    [
        ".jpg", ".jpeg", ".png", ".heic", ".heif", ".dng", ".raw",
        ".mp4", ".mov", ".3gp", ".mkv", ".avi", ".webp"
    ];

    /// <summary>How often the source folders are scanned.</summary>
    public int PollingIntervalSeconds { get; set; } = 30;

    /// <summary>Files modified more recently than this are considered still being written.</summary>
    public int FileSettleDelaySeconds { get; set; } = 8;

    public string[] AllowedExtensions { get; set; } = DefaultAllowedExtensions;

    /// <summary>Upper bound for files ingested per mapping and per pass (0 = unlimited).</summary>
    public int MaxFilesPerPass { get; set; }

    public List<StagingMappingOptions> Mappings { get; set; } = [];
}

/// <summary>A folder monitored on the desktop PC and routed to the NAS (spec §4.1).</summary>
public sealed class StagingMappingOptions
{
    public string Name { get; set; } = string.Empty;
    public string SourceLocalPath { get; set; } = string.Empty;
    public string TargetNasRoot { get; set; } = string.Empty;
    public string TargetDeviceLabel { get; set; } = string.Empty;
    public string? TargetSubfolder { get; set; }
    public int SourceKeepDays { get; set; }
    public bool IncludeSubdirectories { get; set; } = true;

    /// <summary><c>KeepSource</c> or <c>DeleteSource</c>.</summary>
    public string PostIngestAction { get; set; } = "KeepSource";

    public bool IsEnabled { get; set; } = true;
}
