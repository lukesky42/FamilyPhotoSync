using FamilyPhotoSync.Core.Options;
using FamilyPhotoSync.Core.Services;
using FamilyPhotoSync.Core.Smb;
using FamilyPhotoSync.Server.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace FamilyPhotoSync.Tests;

/// <summary>
/// The gallery answers repeated page views from the scan cache instead of walking the share again;
/// a huge archive is only enumerated once per cache window.
/// </summary>
public sealed class ArchiveBrowserCacheTests : IDisposable
{
    // 1×1 PNG.
    private const string OnePixelPng =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"fps-gallery-cache-{Guid.NewGuid():N}");

    public ArchiveBrowserCacheTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best effort cleanup.
        }
    }

    [Fact]
    public async Task A_summary_scan_is_reused_between_page_views()
    {
        var month = Path.Combine(_root, "2026", "11", "LucaPhone");
        WritePhoto(Path.Combine(month, "IMG_one.png"));

        var browser = CreateBrowser(cacheSeconds: 300);

        var first = await browser.GetSummaryAsync();
        Assert.Equal(1, first.TotalFiles);

        WritePhoto(Path.Combine(month, "IMG_two.png"));

        var cached = await browser.GetSummaryAsync();
        Assert.Equal(1, cached.TotalFiles);

        // A zero cache window disables reuse, so the new file shows up immediately.
        var rescanned = await CreateBrowser(cacheSeconds: 0).GetSummaryAsync();
        Assert.Equal(2, rescanned.TotalFiles);
    }

    [Fact]
    public async Task A_month_listing_is_reused_between_page_views()
    {
        var month = Path.Combine(_root, "2026", "11", "LucaPhone");
        WritePhoto(Path.Combine(month, "IMG_one.png"));

        var browser = CreateBrowser(cacheSeconds: 300);

        Assert.Single(await browser.ListMonthAsync(2026, 11));

        WritePhoto(Path.Combine(month, "IMG_two.png"));

        Assert.Single(await browser.ListMonthAsync(2026, 11));
        Assert.Equal(2, (await CreateBrowser(cacheSeconds: 0).ListMonthAsync(2026, 11)).Count);
    }

    [Fact]
    public async Task The_index_survives_a_restart()
    {
        var month = Path.Combine(_root, "2026", "11", "LucaPhone");
        WritePhoto(Path.Combine(month, "IMG_one.png"));

        Assert.Equal(1, (await CreateBrowser(cacheSeconds: 300).GetSummaryAsync()).TotalFiles);

        WritePhoto(Path.Combine(month, "IMG_two.png"));

        // A new instance (as after a service restart) answers from the persisted index instead of
        // blocking the first visitor on a full walk of the share.
        var restarted = await CreateBrowser(cacheSeconds: 300).GetSummaryAsync();
        Assert.Equal(1, restarted.TotalFiles);
    }

    [Fact]
    public async Task Folder_filters_are_answered_from_the_cached_scan()
    {
        WritePhoto(Path.Combine(_root, "2026", "11", "LucaPhone", "IMG_luca.png"));
        WritePhoto(Path.Combine(_root, "2026", "11", "TestPhone", "IMG_a.png"));
        WritePhoto(Path.Combine(_root, "2026", "11", "TestPhone", "IMG_b.png"));

        var browser = CreateBrowser(cacheSeconds: 300);

        var all = await browser.GetSummaryAsync();
        Assert.Equal(3, all.TotalFiles);
        Assert.Equal(["LucaPhone", "TestPhone"], all.Subfolders);
        Assert.Equal(3, all.Months[0].FileCount);

        var luca = await browser.GetSummaryAsync("LucaPhone");
        Assert.Equal(1, luca.Months[0].FileCount);
        Assert.Equal(3, luca.TotalFiles);
    }

    private ArchiveBrowser CreateBrowser(int cacheSeconds)
    {
        var state = new NasStatusState();
        state.Update(new NasStatusSnapshot(true, DateTime.UtcNow, null, _root));

        return new ArchiveBrowser(
            new FakeNasSettingsProvider(_root),
            new FakeNasMonitor(state),
            state,
            new TestOptionsMonitor<AssetStorageOptions>(new AssetStorageOptions { AllowNonUncTargets = true }),
            new TestOptionsMonitor<GalleryOptions>(new GalleryOptions { CacheSeconds = cacheSeconds }),
            new AppPaths
            {
                DataDirectory = Path.Combine(_root, "data"),
                KeyDirectory = Path.Combine(_root, "keys")
            },
            TimeProvider.System,
            NullLogger<ArchiveBrowser>.Instance);
    }

    private void WritePhoto(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Convert.FromBase64String(OnePixelPng));
    }

    private sealed class FakeNasSettingsProvider(string root) : INasSettingsProvider
    {
        public Task<SmbConnectionSettings> GetConnectionSettingsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new SmbConnectionSettings("nas.home", "Photos", null, "svc", "secret", LocalMountPath: root));

        public Task<NasSettingsView> GetViewAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task SaveAsync(NasSettingsUpdate update, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeNasMonitor(NasStatusState state) : INasMonitorService
    {
        public Task<NasStatusSnapshot> CheckAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(state.Current);
    }
}
