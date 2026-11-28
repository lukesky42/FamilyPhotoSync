using FamilyPhotoSync.Core.Data;

namespace FamilyPhotoSync.Core.Storage;

public sealed class IngestRequest
{
    /// <summary>Raw media stream; never buffered fully in memory.</summary>
    public required Stream Content { get; init; }

    /// <summary>Device or source label used as the leaf folder (e.g. <c>LucaPhone</c>).</summary>
    public required string SourceLabel { get; init; }

    /// <summary>
    /// Folder under the date folders. <c>null</c> uses <see cref="SourceLabel"/>; empty string stores
    /// files directly under <c>{yyyy}/{MM}</c>; nested values like <c>Family/Luca</c> are allowed.
    /// </summary>
    public string? TargetSubfolder { get; init; }

    /// <summary>UNC root of the share, e.g. <c>\\192.168.1.50\FamilyPhotos</c>.</summary>
    public required string TargetNasRoot { get; init; }

    public required string FileName { get; init; }

    /// <summary>Hash advertised by the client (<c>X-Sha256</c>); verified when present.</summary>
    public string? ExpectedSha256 { get; init; }

    /// <summary>Fallback capture date (source file timestamp or client header).</summary>
    public DateTime? CapturedDateFallback { get; init; }

    public IngestOrigin Origin { get; init; } = IngestOrigin.StagingIngest;

    public int? DeviceId { get; init; }

    public int? StagingMappingId { get; init; }
}

public enum IngestStatus
{
    Stored = 0,
    Duplicate = 1,
    HashMismatch = 2,
    InvalidRequest = 3,
    Failed = 4
}

public sealed record IngestResult(
    IngestStatus Status,
    string? Message = null,
    string? Sha256 = null,
    long SizeBytes = 0,
    string? RelativePath = null,
    string? FullPath = null,
    string? StoredFileName = null,
    DateTime? CapturedAtLocal = null,
    bool RenamedForCollision = false);

public interface IAssetStorageService
{
    /// <summary>
    /// Streams the content to <c>{root}/.staging/{guid}.tmp</c> while hashing, verifies the
    /// SHA-256, deduplicates, resolves name collisions and atomically moves the file into
    /// <c>{root}/{YYYY}/{MM}/{DD}/{label}/</c> (spec §3.2, §3.3).
    /// </summary>
    Task<IngestResult> IngestAsync(IngestRequest request, CancellationToken cancellationToken = default);
}
