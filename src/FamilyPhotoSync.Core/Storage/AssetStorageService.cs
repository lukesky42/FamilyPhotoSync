using System.Buffers;
using System.Security.Cryptography;
using FamilyPhotoSync.Core.Data;
using FamilyPhotoSync.Core.Options;
using FamilyPhotoSync.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FamilyPhotoSync.Core.Storage;

public sealed class AssetStorageService : IAssetStorageService
{
    private const int BufferSize = 128 * 1024;
    private static readonly HashSet<char> InvalidFileNameChars = [.. Path.GetInvalidFileNameChars()];
    private static readonly HashSet<string> ReservedFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IMediaDateResolver _dateResolver;
    private readonly IActivityLog _activityLog;
    private readonly IOptionsMonitor<AssetStorageOptions> _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AssetStorageService> _logger;

    // A single household pipeline: serialising the dedup+commit section keeps the
    // collision/dedup checks race free without a distributed lock.
    private readonly SemaphoreSlim _commitLock = new(1, 1);

    public AssetStorageService(
        IServiceScopeFactory scopeFactory,
        IMediaDateResolver dateResolver,
        IActivityLog activityLog,
        IOptionsMonitor<AssetStorageOptions> options,
        TimeProvider timeProvider,
        ILogger<AssetStorageService> logger)
    {
        _scopeFactory = scopeFactory;
        _dateResolver = dateResolver;
        _activityLog = activityLog;
        _options = options;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<IngestResult> IngestAsync(IngestRequest request, CancellationToken cancellationToken = default)
    {
        var options = _options.CurrentValue;
        var rootError = NasPath.GetValidationError(request.TargetNasRoot, options.AllowNonUncTargets);
        if (rootError is not null)
        {
            return new IngestResult(IngestStatus.InvalidRequest, rootError);
        }

        var label = SanitizeLabel(request.SourceLabel);
        if (label is null)
        {
            return new IngestResult(IngestStatus.InvalidRequest, "The device or source label is missing or invalid.");
        }

        var fileName = SanitizeFileName(request.FileName);
        if (fileName is null)
        {
            return new IngestResult(IngestStatus.InvalidRequest, "The file name is missing or invalid.");
        }

        var subfolder = ArchivePathBuilder.NormalizeSubfolder(request.TargetSubfolder ?? label);
        if (subfolder is null)
        {
            return new IngestResult(
                IngestStatus.InvalidRequest,
                "The target subfolder is invalid (absolute path, traversal or too deep).");
        }

        var root = request.TargetNasRoot.TrimEnd('\\');
        string? tempPath = null;

        await _commitLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var stagingDirectory = Path.Combine(root, options.StagingFolderName);
            Directory.CreateDirectory(stagingDirectory);

            tempPath = Path.Combine(stagingDirectory, $"{Guid.NewGuid():N}.tmp");

            var (sha256, sizeBytes) = await WriteStagedCopyWithHashAsync(request.Content, tempPath, cancellationToken)
                .ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(request.ExpectedSha256) &&
                !string.Equals(request.ExpectedSha256.Trim(), sha256, StringComparison.OrdinalIgnoreCase))
            {
                SafeDelete(tempPath);
                tempPath = null;

                await _activityLog.WarnAsync(
                    ActivityCategories.Android,
                    $"SHA-256 mismatch for '{fileName}' from '{label}'; upload rejected.",
                    detail: $"expected={request.ExpectedSha256} actual={sha256}",
                    cancellationToken).ConfigureAwait(false);

                return new IngestResult(IngestStatus.HashMismatch, "The computed SHA-256 does not match X-Sha256.", sha256, sizeBytes);
            }

            await using var scope = _scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();

            var existing = await db.SyncedAssets
                .AsNoTracking()
                .FirstOrDefaultAsync(a => a.SourceLabel == label && a.Sha256Hash == sha256, cancellationToken)
                .ConfigureAwait(false);

            if (existing is not null)
            {
                SafeDelete(tempPath);
                tempPath = null;

                return new IngestResult(
                    IngestStatus.Duplicate,
                    "The asset is already present in the catalog.",
                    sha256,
                    sizeBytes,
                    existing.RelativePath,
                    existing.FullPath,
                    existing.StoredFileName,
                    existing.CapturedAtLocal);
            }

            var captureDate = _dateResolver.Resolve(tempPath, request.CapturedDateFallback);

            var relativeDirectory = ArchivePathBuilder.BuildRelativeDirectory(
                captureDate.LocalDate, options.DateFolderLayout, subfolder);

            var targetDirectory = Path.Combine(
                root,
                relativeDirectory.Replace('/', Path.DirectorySeparatorChar));

            Directory.CreateDirectory(targetDirectory);

            var (destinationPath, storedName, renamed) = await ResolveDestinationAsync(
                targetDirectory, fileName, sha256, options.ShortHashLength, cancellationToken).ConfigureAwait(false);

            if (destinationPath is null)
            {
                // Identical bytes are already on disk: keep them and make sure the catalog knows
                // about them, so a rebuilt/lost catalog repopulates without copying anything.
                SafeDelete(tempPath);
                tempPath = null;

                var existingPath = Path.Combine(targetDirectory, storedName);
                var relativeExisting = NasPath.ToRelativeSlashPath(Path.GetRelativePath(root, existingPath));
                var recovered = CreateAsset(request, label, fileName, storedName, relativeExisting, existingPath, sha256, sizeBytes, captureDate);

                db.SyncedAssets.Add(recovered);
                db.IngestLog.Add(new IngestLogEntry
                {
                    TimestampUtc = recovered.SyncedAtUtc,
                    Level = "Information",
                    Category = CategoryFor(request.Origin),
                    Message = $"Recovered existing file '{storedName}' for '{label}'.",
                    Detail = relativeExisting
                });

                try
                {
                    await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (DbUpdateException ex)
                {
                    // Another process already recorded this path; the duplicate answer is still correct.
                    _logger.LogDebug(ex, "Could not record recovered asset {Path}.", existingPath);
                    db.ChangeTracker.Clear();
                }

                return new IngestResult(
                    IngestStatus.Duplicate,
                    "Identical content already exists at the destination path.",
                    sha256,
                    sizeBytes,
                    relativeExisting,
                    existingPath,
                    storedName,
                    captureDate.LocalDate,
                    renamed);
            }

            await MoveWithRetryAsync(tempPath, destinationPath, cancellationToken).ConfigureAwait(false);
            tempPath = null;

            var relativePath = NasPath.ToRelativeSlashPath(Path.GetRelativePath(root, destinationPath));
            var asset = CreateAsset(request, label, fileName, storedName, relativePath, destinationPath, sha256, sizeBytes, captureDate);

            db.SyncedAssets.Add(asset);
            db.IngestLog.Add(new IngestLogEntry
            {
                TimestampUtc = asset.SyncedAtUtc,
                Level = "Information",
                Category = CategoryFor(request.Origin),
                Message = renamed
                    ? $"Stored '{fileName}' as '{storedName}' for '{label}' (name collision)."
                    : $"Stored '{fileName}' for '{label}'.",
                Detail = relativePath
            });

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            return new IngestResult(
                IngestStatus.Stored,
                null,
                sha256,
                sizeBytes,
                relativePath,
                destinationPath,
                storedName,
                captureDate.LocalDate,
                renamed);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Ingest of '{FileName}' from '{Label}' failed.", request.FileName, request.SourceLabel);
            await _activityLog.ErrorAsync(
                request.Origin == IngestOrigin.AndroidUpload ? ActivityCategories.Android : ActivityCategories.Staging,
                $"Ingest failed for '{request.FileName}' from '{request.SourceLabel}'.",
                ex.Message,
                CancellationToken.None).ConfigureAwait(false);

            return new IngestResult(IngestStatus.Failed, ex.Message);
        }
        finally
        {
            if (tempPath is not null)
            {
                SafeDelete(tempPath);
            }

            _commitLock.Release();
        }
    }

    private SyncedAsset CreateAsset(
        IngestRequest request,
        string label,
        string fileName,
        string storedName,
        string relativePath,
        string fullPath,
        string sha256,
        long sizeBytes,
        CaptureDateResult captureDate) => new()
        {
            Sha256Hash = sha256,
            SourceLabel = label,
            OriginalFileName = fileName,
            StoredFileName = storedName,
            RelativePath = relativePath,
            FullPath = fullPath,
            SizeBytes = sizeBytes,
            MediaKind = MediaFileTypes.Classify(fileName),
            CapturedAtLocal = captureDate.LocalDate,
            CaptureDateSource = captureDate.Source,
            Origin = request.Origin,
            DeviceId = request.DeviceId,
            StagingMappingId = request.StagingMappingId,
            SyncedAtUtc = _timeProvider.GetUtcNow().UtcDateTime
        };

    private static string CategoryFor(IngestOrigin origin) =>
        origin == IngestOrigin.AndroidUpload ? ActivityCategories.Android : ActivityCategories.Staging;

    private static async Task<(string Sha256, long SizeBytes)> WriteStagedCopyWithHashAsync(
        Stream source,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        long total = 0;

        try
        {
            await using var file = new FileStream(
                destinationPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                BufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan);

            int read;
            while ((read = await source.ReadAsync(buffer.AsMemory(0, BufferSize), cancellationToken).ConfigureAwait(false)) > 0)
            {
                hash.AppendData(buffer, 0, read);
                await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                total += read;
            }

            await file.FlushAsync(cancellationToken).ConfigureAwait(false);
            file.Flush(flushToDisk: true);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return (Convert.ToHexStringLower(hash.GetHashAndReset()), total);
    }

    /// <summary>
    /// Returns the destination to write to. A <c>null</c> path means the identical file is
    /// already present under its original name, so the upload is a duplicate.
    /// </summary>
    private static async Task<(string? DestinationPath, string StoredName, bool Renamed)> ResolveDestinationAsync(
        string directory,
        string fileName,
        string sha256,
        int shortHashLength,
        CancellationToken cancellationToken)
    {
        var candidate = Path.Combine(directory, fileName);
        if (!File.Exists(candidate))
        {
            return (candidate, fileName, false);
        }

        if (await HashFileAsync(candidate, cancellationToken).ConfigureAwait(false) == sha256)
        {
            return (null, fileName, false);
        }

        var withoutExtension = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        var shortHash = sha256.Length >= shortHashLength ? sha256[..shortHashLength] : sha256;

        for (var attempt = 1; attempt < 1000; attempt++)
        {
            var suffix = attempt == 1 ? shortHash : $"{shortHash}-{attempt}";
            var storedName = $"{withoutExtension}_{suffix}{extension}";
            var path = Path.Combine(directory, storedName);

            if (!File.Exists(path))
            {
                return (path, storedName, true);
            }

            // A previous run (before a catalog reset) may already have stored these bytes here.
            if (await HashFileAsync(path, cancellationToken).ConfigureAwait(false) == sha256)
            {
                return (null, storedName, true);
            }
        }

        var fallbackName = $"{withoutExtension}_{Guid.NewGuid():N}{extension}";
        return (Path.Combine(directory, fallbackName), fallbackName, true);
    }

    private static async Task<string> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            BufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
    }

    private static async Task MoveWithRetryAsync(string source, string destination, CancellationToken cancellationToken)
    {
        const int attempts = 4;

        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                File.Move(source, destination, overwrite: false);
                return;
            }
            catch (IOException) when (attempt < attempts)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(150 * attempt), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static void SafeDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Leftover .tmp files are harmless and cleaned up by the staging sweeper.
        }
        catch (UnauthorizedAccessException)
        {
            // Same as above.
        }
    }

    private static string? SanitizeLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return null;
        }

        var cleaned = new string(label.Trim()
            .Select(c => InvalidFileNameChars.Contains(c) || c is '\\' or '/' ? '_' : c)
            .ToArray());

        cleaned = cleaned.Trim('.', ' ');

        return cleaned.Length == 0 ? null : cleaned.Length > 96 ? cleaned[..96] : cleaned;
    }

    private static string? SanitizeFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        // Clients may send a full path; keep only the leaf name (also blocks traversal).
        var candidate = fileName.Replace('\\', '/');
        var slashIndex = candidate.LastIndexOf('/');
        if (slashIndex >= 0)
        {
            candidate = candidate[(slashIndex + 1)..];
        }

        candidate = new string(candidate
            .Select(c => InvalidFileNameChars.Contains(c) || char.IsControl(c) ? '_' : c)
            .ToArray())
            .Trim()
            .Trim('.');

        if (candidate.Length == 0)
        {
            return null;
        }

        var baseName = Path.GetFileNameWithoutExtension(candidate);
        if (ReservedFileNames.Contains(baseName))
        {
            candidate = "_" + candidate;
        }

        if (candidate.Length > 180)
        {
            var extension = Path.GetExtension(candidate);
            var stem = Path.GetFileNameWithoutExtension(candidate);
            var maxStem = Math.Max(1, 180 - extension.Length);
            candidate = stem[..Math.Min(stem.Length, maxStem)] + extension;
        }

        return candidate;
    }
}
