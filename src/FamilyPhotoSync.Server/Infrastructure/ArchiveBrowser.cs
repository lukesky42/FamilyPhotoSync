using FamilyPhotoSync.Core.Options;
using FamilyPhotoSync.Core.Services;
using FamilyPhotoSync.Core.Smb;
using FamilyPhotoSync.Core.Storage;
using Microsoft.Extensions.Options;

namespace FamilyPhotoSync.Server.Infrastructure;

public sealed record ArchiveMonthSummary(int Year, int Month, int FileCount, long TotalBytes);

/// <summary>
/// Files grouped by year/month plus the target subfolders (device labels) present in the archive.
/// <paramref name="TotalFiles"/> counts every media file, ignoring any filter.
/// </summary>
public sealed record ArchiveSummary(
    IReadOnlyList<ArchiveMonthSummary> Months,
    IReadOnlyList<string> Subfolders,
    int TotalFiles);

/// <summary>A media file inside the archive; <paramref name="Subfolder"/> is the target folder under the date folders (empty for the root).</summary>
public sealed record ArchiveEntry(
    string RelativePath,
    string FileName,
    string Subfolder,
    long SizeBytes,
    DateTime LastWriteLocal,
    bool IsVideo,
    bool IsPreviewable);

public sealed record ArchiveFileHandle(Stream Content, string ContentType, string FileName, long Length);

/// <summary>
/// Read-only view of the NAS archive used by the public gallery. Every path is validated against the
/// archive root, so a crafted <c>path</c> parameter cannot escape it.
/// </summary>
public interface IArchiveBrowser
{
    /// <summary>
    /// Months and available target subfolders. <paramref name="subfolder"/> filters the month counts:
    /// <c>null</c> = every folder, <c>""</c> = the date-folder root, otherwise a subfolder value.
    /// </summary>
    Task<ArchiveSummary> GetSummaryAsync(string? subfolder = null, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ArchiveEntry>> ListMonthAsync(
        int year,
        int month,
        string? subfolder = null,
        CancellationToken cancellationToken = default);

    Task<ArchiveFileHandle?> OpenAsync(string? relativePath, CancellationToken cancellationToken = default);

    /// <summary>Absolute path of a file inside the archive, or <c>null</c> when the path is unsafe.</summary>
    Task<string?> ResolveExistingFileAsync(string? relativePath, CancellationToken cancellationToken = default);
}

public sealed class ArchiveBrowser(
    INasSettingsProvider nasSettings,
    INasMonitorService nasMonitor,
    NasStatusState nasState,
    IOptionsMonitor<AssetStorageOptions> storageOptions,
    TimeProvider timeProvider) : IArchiveBrowser
{
    private static readonly string[] PreviewableExtensions = [".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif", ".tif", ".tiff"];
    private static readonly TimeSpan NasStatusFreshness = TimeSpan.FromMinutes(2);

    /// <summary>Token used in gallery URLs for "files directly under the date folders".</summary>
    public const string RootFolderToken = "(root)";

    /// <summary>
    /// Maps a gallery <c>folder</c> query value to a subfolder filter: <c>null</c> = all folders,
    /// <c>""</c> = the date-folder root, otherwise the subfolder value itself.
    /// </summary>
    public static string? NormalizeFolderFilter(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return null;
        }

        var value = folder.Trim().Replace('\\', '/').Trim('/');
        return string.Equals(value, RootFolderToken, StringComparison.OrdinalIgnoreCase) ? string.Empty : value;
    }

    public async Task<ArchiveSummary> GetSummaryAsync(string? subfolder = null, CancellationToken cancellationToken = default)
    {
        var root = await EnsureRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || !Directory.Exists(root))
        {
            return new ArchiveSummary([], [], 0);
        }

        var filter = NormalizeFolderFilter(subfolder);
        var months = new List<ArchiveMonthSummary>();
        var subfolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var totalFiles = 0;

        foreach (var yearDirectory in SafeDirectories(root))
        {
            if (!int.TryParse(Path.GetFileName(yearDirectory), out var year) || year is < 1990 or > 2200)
            {
                continue;
            }

            foreach (var monthDirectory in SafeDirectories(yearDirectory))
            {
                if (!int.TryParse(Path.GetFileName(monthDirectory), out var month) || month is < 1 or > 12)
                {
                    continue;
                }

                var fileCount = 0;
                long totalBytes = 0;

                foreach (var file in SafeFiles(monthDirectory))
                {
                    if (!MediaFileTypes.IsKnownMedia(Path.GetExtension(file)))
                    {
                        continue;
                    }

                    totalFiles++;
                    var fileFolder = SubfolderFor(root, file);
                    subfolders.Add(fileFolder);

                    if (filter is not null && !string.Equals(fileFolder, filter, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    fileCount++;
                    totalBytes += SafeLength(file);
                }

                if (fileCount == 0)
                {
                    continue;
                }

                months.Add(new ArchiveMonthSummary(year, month, fileCount, totalBytes));
            }
        }

        return new ArchiveSummary(
            months
                .OrderByDescending(m => m.Year)
                .ThenByDescending(m => m.Month)
                .ToList(),
            subfolders
                .OrderBy(f => f.Length == 0 ? " " : f, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            totalFiles);
    }

    public async Task<IReadOnlyList<ArchiveEntry>> ListMonthAsync(
        int year,
        int month,
        string? subfolder = null,
        CancellationToken cancellationToken = default)
    {
        var root = await EnsureRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || year is < 1990 or > 2200 || month is < 1 or > 12)
        {
            return [];
        }

        var monthDirectory = Path.Combine(root, year.ToString("0000"), month.ToString("00"));
        if (!Directory.Exists(monthDirectory))
        {
            return [];
        }

        var filter = NormalizeFolderFilter(subfolder);
        var entries = new List<ArchiveEntry>();

        foreach (var file in SafeFiles(monthDirectory))
        {
            var extension = Path.GetExtension(file);
            if (!MediaFileTypes.IsKnownMedia(extension))
            {
                continue;
            }

            var fileFolder = SubfolderFor(root, file);
            if (filter is not null && !string.Equals(fileFolder, filter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');

            entries.Add(new ArchiveEntry(
                relative,
                Path.GetFileName(file),
                fileFolder,
                SafeLength(file),
                SafeLastWrite(file),
                MediaFileTypes.Classify(extension) == Core.Data.MediaKind.Video,
                PreviewableExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase)));
        }

        return entries
            .OrderByDescending(e => e.LastWriteLocal)
            .ThenBy(e => e.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<ArchiveFileHandle?> OpenAsync(string? relativePath, CancellationToken cancellationToken = default)
    {
        var fullPath = await ResolveExistingFileAsync(relativePath, cancellationToken).ConfigureAwait(false);
        if (fullPath is null)
        {
            return null;
        }

        var stream = new FileStream(
            fullPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 128 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        return new ArchiveFileHandle(
            stream,
            ContentTypeFor(fullPath),
            Path.GetFileName(fullPath),
            stream.Length);
    }

    /// <summary>Absolute path of a file inside the archive, or <c>null</c> when the path is not safe.</summary>
    public async Task<string?> ResolveExistingFileAsync(string? relativePath, CancellationToken cancellationToken = default)
    {
        var root = await EnsureRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || string.IsNullOrWhiteSpace(relativePath))
        {
            return null;
        }

        var normalised = relativePath.Trim().Replace('\\', '/').TrimStart('/');

        if (normalised.Contains("..", StringComparison.Ordinal) || normalised.Contains(':'))
        {
            return null;
        }

        var full = Path.GetFullPath(Path.Combine(root, normalised.Replace('/', Path.DirectorySeparatorChar)));
        var rootWithSeparator = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        if (!full.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (!File.Exists(full) || !MediaFileTypes.IsKnownMedia(Path.GetExtension(full)))
        {
            return null;
        }

        // Never serve the staging area or any dot-directory.
        var segments = Path.GetRelativePath(root, full)
            .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);

        if (segments.Any(s => s.StartsWith(".", StringComparison.Ordinal)))
        {
            return null;
        }

        return full;
    }

    public static string ContentTypeFor(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".webp" => "image/webp",
            ".gif" => "image/gif",
            ".bmp" => "image/bmp",
            ".tif" or ".tiff" => "image/tiff",
            ".heic" or ".heif" => "image/heic",
            ".mp4" or ".m4v" => "video/mp4",
            ".mov" => "video/quicktime",
            ".3gp" => "video/3gpp",
            ".mkv" => "video/x-matroska",
            ".avi" => "video/x-msvideo",
            ".webm" => "video/webm",
            _ => "application/octet-stream"
        };

    private async Task<string?> EnsureRootAsync(CancellationToken cancellationToken)
    {
        var settings = await nasSettings.GetConnectionSettingsAsync(cancellationToken).ConfigureAwait(false);
        if (!settings.IsConfigured)
        {
            return null;
        }

        var allowLocal = storageOptions.CurrentValue.AllowNonUncTargets;
        if (NasPath.GetValidationError(settings.ShareRoot, allowLocal) is not null)
        {
            return null;
        }

        var status = nasState.Current;
        if (!status.Connected || timeProvider.GetUtcNow() - status.CheckedAtUtc > NasStatusFreshness)
        {
            var result = await nasMonitor.CheckAsync(cancellationToken).ConfigureAwait(false);
            if (!result.Connected)
            {
                return null;
            }
        }

        return settings.ShareRoot.TrimEnd('\\');
    }

    private static string SubfolderFor(string root, string file)
    {
        var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
        var directory = Path.GetDirectoryName(relative)?.Replace('\\', '/') ?? string.Empty;
        return ExtractSubfolder(directory);
    }

    /// <summary>
    /// Strips the leading date segments (<c>yyyy</c>, <c>MM</c> and the optional <c>dd</c>) so the
    /// Month and Day layouts both map a file to the same target subfolder.
    /// </summary>
    public static string ExtractSubfolder(string relativeDirectory)
    {
        var parts = relativeDirectory.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var index = 0;

        if (index < parts.Length && parts[index].Length == 4 &&
            int.TryParse(parts[index], out var year) && year is >= 1990 and <= 2200)
        {
            index++;
        }

        if (index < parts.Length && parts[index].Length == 2 &&
            int.TryParse(parts[index], out var month) && month is >= 1 and <= 12)
        {
            index++;
        }

        if (index < parts.Length && parts[index].Length == 2 &&
            int.TryParse(parts[index], out var day) && day is >= 1 and <= 31)
        {
            index++;
        }

        return string.Join('/', parts[index..]);
    }

    private static IEnumerable<string> SafeDirectories(string path)
    {
        try
        {
            return Directory.EnumerateDirectories(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static IEnumerable<string> SafeFiles(string path)
    {
        try
        {
            return Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static long SafeLength(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static DateTime SafeLastWrite(string path)
    {
        try
        {
            return File.GetLastWriteTime(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DateTime.MinValue;
        }
    }
}
