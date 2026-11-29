using System.Globalization;
using System.Text;
using FamilyPhotoSync.Core.Data;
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
    IOptionsMonitor<GalleryOptions> galleryOptions,
    AppPaths paths,
    TimeProvider timeProvider,
    ILogger<ArchiveBrowser> logger) : IArchiveBrowser
{
    private static readonly string[] PreviewableExtensions = [".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif", ".tif", ".tiff"];
    private static readonly TimeSpan NasStatusFreshness = TimeSpan.FromMinutes(2);

    /// <summary>How many month listings stay cached; browsing a huge archive must not grow forever.</summary>
    private const int MonthCacheLimit = 60;

    // The last scan survives a restart, so the first visitor of the day does not wait for a full
    // walk of a huge archive (it is refreshed in the background when it is older than CacheSeconds).
    private const string IndexFileName = "gallery-index.txt";
    private const string IndexVersion = "fps-gallery-index-1";

    // One scan of the share at a time: opening the gallery with a dozen tiles must not start a
    // dozen parallel NAS enumerations.
    private readonly SemaphoreSlim _scanGate = new(1, 1);
    private readonly object _cacheLock = new();
    private readonly Dictionary<string, MonthListing> _monthListings = new(StringComparer.Ordinal);
    private ArchiveSnapshot? _snapshot;
    private bool _snapshotRefreshRunning;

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

    /// <summary>
    /// Normalises a <c>Gallery:ExcludedFolders</c> entry: separators are unified and an accidental
    /// <c>yyyy/MM[/dd]</c> prefix is removed, so <c>LucaPhone</c> and <c>2015/12/LucaPhone</c> mean
    /// the same hidden folder.
    /// </summary>
    public static string NormalizeExcludedFolder(string? folder) =>
        string.IsNullOrWhiteSpace(folder)
            ? string.Empty
            : ExtractSubfolder(folder.Trim().Replace('\\', '/').Trim('/'));

    public async Task<ArchiveSummary> GetSummaryAsync(string? subfolder = null, CancellationToken cancellationToken = default)
    {
        var root = await EnsureRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return new ArchiveSummary([], [], 0);
        }

        var options = galleryOptions.CurrentValue;
        var exclusions = ArchiveExclusions.From(options.ExcludedFolders);
        var timeToLive = TimeSpan.FromSeconds(Math.Max(0, options.CacheSeconds));

        var snapshot = await GetSnapshotAsync(root, exclusions, timeToLive, cancellationToken).ConfigureAwait(false);

        return new ArchiveSummary(
            snapshot.BuildMonths(NormalizeFolderFilter(subfolder)),
            snapshot.Subfolders,
            snapshot.TotalFiles);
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

        var options = galleryOptions.CurrentValue;
        var exclusions = ArchiveExclusions.From(options.ExcludedFolders);
        var timeToLive = TimeSpan.FromSeconds(Math.Max(0, options.CacheSeconds));

        var entries = await GetMonthEntriesAsync(root, year, month, exclusions, timeToLive, cancellationToken)
            .ConfigureAwait(false);

        var filter = NormalizeFolderFilter(subfolder);
        return filter is null
            ? entries
            : entries.Where(e => string.Equals(e.Subfolder, filter, StringComparison.OrdinalIgnoreCase)).ToList();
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

        // Folders hidden from the gallery are not served either, so a stale link cannot pull an
        // "old" folder back in (and prime the thumbnail cache with it).
        var exclusions = ArchiveExclusions.From(galleryOptions.CurrentValue.ExcludedFolders);
        if (!exclusions.IsEmpty && exclusions.IsExcluded(ExtractSubfolder(string.Join('/', segments[..^1]))))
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

    private async Task<ArchiveSnapshot> GetSnapshotAsync(
        string root,
        ArchiveExclusions exclusions,
        TimeSpan timeToLive,
        CancellationToken cancellationToken)
    {
        var key = SnapshotKey(root, exclusions);
        var cached = Volatile.Read(ref _snapshot);

        if (cached is null || cached.Key != key)
        {
            // First request after a restart: reuse the index written by the previous process.
            cached = LoadPersistedSnapshot(key);
            if (cached is not null)
            {
                Volatile.Write(ref _snapshot, cached);
            }
        }

        if (cached is not null && cached.Key == key)
        {
            if (timeToLive > TimeSpan.Zero && timeProvider.GetUtcNow() - cached.ScannedUtc < timeToLive)
            {
                return cached;
            }

            if (timeToLive > TimeSpan.Zero)
            {
                // Serve the previous scan and refresh it in the background, so a page view never
                // waits for a full enumeration of the share.
                StartBackgroundRefresh(root, exclusions, key, timeToLive);
                return cached;
            }
        }

        return await RefreshSnapshotAsync(root, exclusions, key, timeToLive, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ArchiveSnapshot> RefreshSnapshotAsync(
        string root,
        ArchiveExclusions exclusions,
        string key,
        TimeSpan timeToLive,
        CancellationToken cancellationToken)
    {
        await _scanGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Another request may have refreshed the index while this one waited for the gate.
            var cached = Volatile.Read(ref _snapshot);
            if (cached is not null && cached.Key == key &&
                timeToLive > TimeSpan.Zero && timeProvider.GetUtcNow() - cached.ScannedUtc < timeToLive)
            {
                return cached;
            }

            var snapshot = await Task.Run(() => Scan(root, exclusions, key), cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref _snapshot, snapshot);

            if (timeToLive > TimeSpan.Zero)
            {
                PersistSnapshot(snapshot);
            }

            return snapshot;
        }
        finally
        {
            _scanGate.Release();
        }
    }

    private void StartBackgroundRefresh(string root, ArchiveExclusions exclusions, string key, TimeSpan timeToLive)
    {
        lock (_cacheLock)
        {
            if (_snapshotRefreshRunning)
            {
                return;
            }

            _snapshotRefreshRunning = true;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await RefreshSnapshotAsync(root, exclusions, key, timeToLive, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Refreshing the gallery index of {Root} failed; the previous scan stays in use.", root);
            }
            finally
            {
                lock (_cacheLock)
                {
                    _snapshotRefreshRunning = false;
                }
            }
        });
    }

    private static string SnapshotKey(string root, ArchiveExclusions exclusions) => $"{root}\u0000{exclusions.Key}";

    /// <summary>Writes the index so the next process start can answer the first page view immediately.</summary>
    private void PersistSnapshot(ArchiveSnapshot snapshot)
    {
        try
        {
            Directory.CreateDirectory(paths.DataDirectory);
            var target = Path.Combine(paths.DataDirectory, IndexFileName);
            var temp = target + ".tmp";

            var builder = new StringBuilder();
            builder.Append(IndexVersion).Append('\n');
            builder.Append(snapshot.ScannedUtc.UtcTicks.ToString(CultureInfo.InvariantCulture)).Append('\n');
            builder.Append(snapshot.Key).Append('\n');

            foreach (var month in snapshot.Months)
            {
                foreach (var (folder, totals) in month.Folders)
                {
                    builder
                        .Append(month.Year.ToString(CultureInfo.InvariantCulture)).Append('\t')
                        .Append(month.Month.ToString(CultureInfo.InvariantCulture)).Append('\t')
                        .Append(folder).Append('\t')
                        .Append(totals.FileCount.ToString(CultureInfo.InvariantCulture)).Append('\t')
                        .Append(totals.TotalBytes.ToString(CultureInfo.InvariantCulture)).Append('\n');
                }
            }

            File.WriteAllText(temp, builder.ToString());
            File.Move(temp, target, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The index is an optimisation only: a read-only data folder must not break the gallery.
            logger.LogDebug(ex, "The gallery index could not be written to {Directory}.", paths.DataDirectory);
        }
    }

    /// <summary>The index written by a previous process, or <c>null</c> when it is missing, stale-format or for another archive.</summary>
    private ArchiveSnapshot? LoadPersistedSnapshot(string key)
    {
        try
        {
            var target = Path.Combine(paths.DataDirectory, IndexFileName);
            if (!File.Exists(target))
            {
                return null;
            }

            using var reader = new StreamReader(target);
            if (reader.ReadLine() != IndexVersion ||
                !long.TryParse(reader.ReadLine(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ticks) ||
                reader.ReadLine() != key)
            {
                return null;
            }

            var months = new Dictionary<(int Year, int Month), Dictionary<string, FolderTotals>>();

            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                var parts = line.Split('\t');
                if (parts.Length != 5 ||
                    !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var year) ||
                    !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var month) ||
                    !int.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var fileCount) ||
                    !long.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var totalBytes))
                {
                    return null;
                }

                if (!months.TryGetValue((year, month), out var folders))
                {
                    folders = new Dictionary<string, FolderTotals>(StringComparer.OrdinalIgnoreCase);
                    months[(year, month)] = folders;
                }

                folders[parts[2]] = new FolderTotals(fileCount, totalBytes);
            }

            var scanned = months
                .OrderBy(entry => entry.Key.Year)
                .ThenBy(entry => entry.Key.Month)
                .Select(entry => new ScannedMonth(entry.Key.Year, entry.Key.Month, entry.Value))
                .ToList();

            return new ArchiveSnapshot(
                key,
                new DateTimeOffset(ticks, TimeSpan.Zero),
                scanned,
                scanned
                    .SelectMany(month => month.Folders.Keys)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(folder => folder.Length == 0 ? " " : folder, StringComparer.OrdinalIgnoreCase)
                    .ToList(),
                scanned.Sum(month => month.Folders.Values.Sum(totals => totals.FileCount)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Walks years and months once, keeping per-month, per-subfolder totals so any later filter is
    /// answered from memory instead of from another NAS enumeration.
    /// </summary>
    private ArchiveSnapshot Scan(string root, ArchiveExclusions exclusions, string key)
    {
        var months = new List<ScannedMonth>();
        var subfolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var totalFiles = 0;

        foreach (var yearDirectory in SafeDirectories(root))
        {
            if (!TryParseYear(Path.GetFileName(yearDirectory), out var year))
            {
                continue;
            }

            foreach (var monthDirectory in SafeDirectories(yearDirectory))
            {
                if (!TryParseMonth(Path.GetFileName(monthDirectory), out var month))
                {
                    continue;
                }

                var folders = new Dictionary<string, FolderTotals>(StringComparer.OrdinalIgnoreCase);

                ForEachMediaFile(monthDirectory, root, exclusions, (file, folder) =>
                {
                    var length = SafeLength(file);
                    folders[folder] = folders.TryGetValue(folder, out var totals)
                        ? totals with { FileCount = totals.FileCount + 1, TotalBytes = totals.TotalBytes + length }
                        : new FolderTotals(1, length);

                    subfolders.Add(folder);
                    totalFiles++;
                }, CancellationToken.None);

                if (folders.Count > 0)
                {
                    months.Add(new ScannedMonth(year, month, folders));
                }
            }
        }

        return new ArchiveSnapshot(
            key,
            timeProvider.GetUtcNow(),
            months,
            subfolders
                .OrderBy(f => f.Length == 0 ? " " : f, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            totalFiles);
    }

    private IReadOnlyList<ArchiveEntry> ScanMonth(string root, int year, int month, ArchiveExclusions exclusions)
    {
        var monthDirectory = Path.Combine(root, year.ToString("0000"), month.ToString("00"));
        if (!Directory.Exists(monthDirectory))
        {
            return [];
        }

        var entries = new List<ArchiveEntry>();

        ForEachMediaFile(monthDirectory, root, exclusions, (file, folder) =>
        {
            var extension = file.Extension;

            entries.Add(new ArchiveEntry(
                Path.GetRelativePath(root, file.FullName).Replace('\\', '/'),
                file.Name,
                folder,
                SafeLength(file),
                SafeLastWrite(file),
                MediaFileTypes.Classify(extension) == MediaKind.Video,
                PreviewableExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase)));
        }, CancellationToken.None);

        entries.Sort((left, right) =>
        {
            var byDate = right.LastWriteLocal.CompareTo(left.LastWriteLocal);
            return byDate != 0
                ? byDate
                : string.Compare(left.FileName, right.FileName, StringComparison.OrdinalIgnoreCase);
        });

        return entries;
    }

    private async Task<IReadOnlyList<ArchiveEntry>> GetMonthEntriesAsync(
        string root,
        int year,
        int month,
        ArchiveExclusions exclusions,
        TimeSpan timeToLive,
        CancellationToken cancellationToken)
    {
        var key = $"{SnapshotKey(root, exclusions)}\u0000{year:0000}-{month:00}";

        if (TryGetCachedMonth(key, timeToLive) is { } cached)
        {
            return cached;
        }

        await _scanGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (TryGetCachedMonth(key, timeToLive) is { } refreshed)
            {
                return refreshed;
            }

            var entries = await Task.Run(() => ScanMonth(root, year, month, exclusions), cancellationToken)
                .ConfigureAwait(false);

            if (timeToLive > TimeSpan.Zero)
            {
                lock (_cacheLock)
                {
                    _monthListings[key] = new MonthListing(timeProvider.GetUtcNow(), entries);
                    TrimMonthCache();
                }
            }

            return entries;
        }
        finally
        {
            _scanGate.Release();
        }
    }

    private IReadOnlyList<ArchiveEntry>? TryGetCachedMonth(string key, TimeSpan timeToLive)
    {
        if (timeToLive <= TimeSpan.Zero)
        {
            return null;
        }

        lock (_cacheLock)
        {
            return _monthListings.TryGetValue(key, out var cached) &&
                timeProvider.GetUtcNow() - cached.ScannedUtc < timeToLive
                ? cached.Entries
                : null;
        }
    }

    /// <summary>Must be called while holding <see cref="_cacheLock"/>.</summary>
    private void TrimMonthCache()
    {
        if (_monthListings.Count <= MonthCacheLimit)
        {
            return;
        }

        var expired = _monthListings
            .OrderBy(entry => entry.Value.ScannedUtc)
            .Take(_monthListings.Count - MonthCacheLimit)
            .Select(entry => entry.Key)
            .ToList();

        foreach (var key in expired)
        {
            _monthListings.Remove(key);
        }
    }

    /// <summary>
    /// Visits every media file below a month folder, descending into subfolders except the ones the
    /// gallery must hide (<see cref="GalleryOptions.ExcludedFolders"/>) — hidden folders are pruned,
    /// never enumerated.
    /// </summary>
    private static void ForEachMediaFile(
        string monthDirectory,
        string root,
        ArchiveExclusions exclusions,
        Action<FileInfo, string> visit,
        CancellationToken cancellationToken)
    {
        var pending = new Stack<string>();
        pending.Push(monthDirectory);

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var current = pending.Pop();
            var folder = ExtractSubfolder(RelativeDirectory(root, current));

            FileInfo[] files;
            DirectoryInfo[] directories;
            try
            {
                var directory = new DirectoryInfo(current);
                files = directory.GetFiles();
                directories = directory.GetDirectories();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A single unreadable folder must not abort the whole scan.
                continue;
            }

            foreach (var directory in directories)
            {
                if (directory.Name.StartsWith(".", StringComparison.Ordinal))
                {
                    continue;
                }

                if (!exclusions.IsEmpty &&
                    exclusions.IsExcluded(ExtractSubfolder(RelativeDirectory(root, directory.FullName))))
                {
                    continue;
                }

                pending.Push(directory.FullName);
            }

            foreach (var file in files)
            {
                if (!MediaFileTypes.IsKnownMedia(file.Extension))
                {
                    continue;
                }

                if (!exclusions.IsEmpty && exclusions.IsExcluded(folder))
                {
                    continue;
                }

                visit(file, folder);
            }
        }
    }

    private static string RelativeDirectory(string root, string directory)
    {
        var relative = Path.GetRelativePath(root, directory).Replace('\\', '/');
        return relative == "." ? string.Empty : relative;
    }

    private static bool TryParseYear(string name, out int year) =>
        int.TryParse(name, out year) && year is >= 1990 and <= 2200;

    private static bool TryParseMonth(string name, out int month) =>
        int.TryParse(name, out month) && month is >= 1 and <= 12;

    private sealed record FolderTotals(int FileCount, long TotalBytes);

    private sealed record ScannedMonth(int Year, int Month, IReadOnlyDictionary<string, FolderTotals> Folders);

    private sealed record MonthListing(DateTimeOffset ScannedUtc, IReadOnlyList<ArchiveEntry> Entries);

    private sealed record ArchiveSnapshot(
        string Key,
        DateTimeOffset ScannedUtc,
        IReadOnlyList<ScannedMonth> Months,
        IReadOnlyList<string> Subfolders,
        int TotalFiles)
    {
        /// <summary>
        /// Month summaries for a folder filter: <c>null</c> = every folder, <c>""</c> = the
        /// date-folder root, otherwise one subfolder. Newest month first.
        /// </summary>
        public IReadOnlyList<ArchiveMonthSummary> BuildMonths(string? folderFilter)
        {
            var result = new List<ArchiveMonthSummary>(Months.Count);

            foreach (var month in Months)
            {
                var fileCount = 0;
                long totalBytes = 0;

                foreach (var (folder, totals) in month.Folders)
                {
                    if (folderFilter is not null && !string.Equals(folder, folderFilter, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    fileCount += totals.FileCount;
                    totalBytes += totals.TotalBytes;
                }

                if (fileCount > 0)
                {
                    result.Add(new ArchiveMonthSummary(month.Year, month.Month, fileCount, totalBytes));
                }
            }

            result.Sort((left, right) => left.Year != right.Year
                ? right.Year.CompareTo(left.Year)
                : right.Month.CompareTo(left.Month));

            return result;
        }
    }

    /// <summary>
    /// Normalised <see cref="GalleryOptions.ExcludedFolders"/>: a folder also hides everything below it.
    /// </summary>
    private sealed class ArchiveExclusions
    {
        private ArchiveExclusions(string[] folders) => Folders = folders;

        public static ArchiveExclusions Empty { get; } = new([]);

        private string[] Folders { get; }

        public bool IsEmpty => Folders.Length == 0;

        /// <summary>Stable identity of the exclusion list, used as part of the cache keys.</summary>
        public string Key => string.Join('\u0001', Folders);

        public static ArchiveExclusions From(IEnumerable<string>? folders)
        {
            if (folders is null)
            {
                return Empty;
            }

            var normalized = folders
                .Select(NormalizeExcludedFolder)
                .Where(folder => folder.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(folder => folder, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            return normalized.Length == 0 ? Empty : new ArchiveExclusions(normalized);
        }

        public bool IsExcluded(string subfolder)
        {
            foreach (var folder in Folders)
            {
                if (subfolder.Equals(folder, StringComparison.OrdinalIgnoreCase) ||
                    subfolder.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
    }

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

    private static long SafeLength(FileInfo file)
    {
        try
        {
            return file.Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static DateTime SafeLastWrite(FileInfo file)
    {
        try
        {
            return file.LastWriteTime;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DateTime.MinValue;
        }
    }
}
