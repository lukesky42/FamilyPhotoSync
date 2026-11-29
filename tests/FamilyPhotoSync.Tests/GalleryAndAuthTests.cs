using System.Net;
using System.Text.RegularExpressions;
using FamilyPhotoSync.Server.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;

namespace FamilyPhotoSync.Tests;

/// <summary>Factory with the application password configured (AdminAuth).</summary>
public sealed class AuthEnabledFactory : FamilyPhotoSyncAppFactory
{
    public const string User = "admin";
    public const string Password = "test-password";

    public AuthEnabledFactory()
        : base(requireAdminAuth: true, useLocalArchive: false)
    {
    }
}

/// <summary>Factory whose NAS root is a local folder pre-filled with a couple of files.</summary>
public sealed class GalleryFactory : FamilyPhotoSyncAppFactory
{
    public const string RootFileName = "IMG_root.png";
    public const string DeviceFileName = "IMG_device.png";
    public const string TestPhoneFileName = "IMG_testphone.png";
    public const string BigPhotoFileName = "IMG_big.jpg";
    public const string RotatedPhotoFileName = "IMG_rotated.jpg";
    public const string BrokenPhotoFileName = "IMG_broken.jpg";

    /// <summary>Media files written to 2026/11 — the staging file and notes.txt must not be counted.</summary>
    public const int NovemberFileCount = 6;

    // 1×1 PNG.
    private const string OnePixelPngBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    public GalleryFactory()
        : base(requireAdminAuth: false, useLocalArchive: true)
    {
        var root = ArchiveRoot!;
        WriteFile(Path.Combine(root, "2026", "11", "LucaPhone", DeviceFileName));
        WriteFile(Path.Combine(root, "2026", "11", "TestPhone", TestPhoneFileName));
        WriteFile(Path.Combine(root, "2026", "11", RootFileName));
        WriteFile(Path.Combine(root, "2026", "10", "LucaPhone", "IMG_october.png"));
        WriteBigPhoto(Path.Combine(root, "2026", "11", "LucaPhone", BigPhotoFileName));
        WriteRotatedPhoto(Path.Combine(root, "2026", "11", "LucaPhone", RotatedPhotoFileName));
        WriteBrokenPhoto(Path.Combine(root, "2026", "11", BrokenPhotoFileName));
        // Must never be served: staging area and non-media files.
        WriteFile(Path.Combine(root, ".staging", "half-written.png"));
        File.WriteAllText(Path.Combine(root, "2026", "11", "notes.txt"), "not media");
    }

    private static void WriteFile(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Convert.FromBase64String(OnePixelPngBase64));
    }

    /// <summary>A .jpg the decoder rejects: the "no preview" answer must be cached, not retried.</summary>
    private static void WriteBrokenPhoto(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "this is not a jpeg");
    }

    /// <summary>Phone-sized photo: the thumbnail path has to downscale it, not just copy it.</summary>
    private static void WriteBigPhoto(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        using var bitmap = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(4032, 3024));
        using (var canvas = new SkiaSharp.SKCanvas(bitmap))
        {
            canvas.Clear(new SkiaSharp.SKColor(30, 90, 160));
            using var paint = new SkiaSharp.SKPaint { Color = new SkiaSharp.SKColor(220, 40, 40) };
            canvas.DrawCircle(2016, 1512, 900, paint);
        }

        using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 85);
        File.WriteAllBytes(path, data.ToArray());
    }

    /// <summary>
    /// Landscape pixels tagged EXIF orientation 6 ("rotate 90° CW"), like a phone photo taken in
    /// portrait: the thumbnail has to come out portrait, not sideways.
    /// </summary>
    private static void WriteRotatedPhoto(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        using var bitmap = new SkiaSharp.SKBitmap(new SkiaSharp.SKImageInfo(800, 400));
        using (var canvas = new SkiaSharp.SKCanvas(bitmap))
        {
            canvas.Clear(new SkiaSharp.SKColor(20, 130, 60));
        }

        using var image = SkiaSharp.SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 85);

        File.WriteAllBytes(path, WithOrientation(data.ToArray(), orientation: 6));
    }

    private static byte[] WithOrientation(byte[] jpeg, ushort orientation)
    {
        // Minimal big-endian TIFF block with a single IFD0 entry (Orientation) inside an EXIF APP1.
        var tiff = new byte[8 + 2 + 12 + 4];
        tiff[0] = (byte)'M';
        tiff[1] = (byte)'M';
        tiff[3] = 0x2A;
        tiff[7] = 8;
        tiff[9] = 1;
        tiff[10] = 0x01;
        tiff[11] = 0x12;
        tiff[13] = 3;
        tiff[17] = 1;
        tiff[18] = (byte)(orientation >> 8);
        tiff[19] = (byte)(orientation & 0xFF);

        var payload = new byte[6 + tiff.Length];
        "Exif\0\0"u8.CopyTo(payload);
        tiff.CopyTo(payload, 6);

        var length = payload.Length + 2;
        var header = new byte[] { 0xFF, 0xE1, (byte)(length >> 8), (byte)(length & 0xFF) };

        return [.. jpeg[..2], .. header, .. payload, .. jpeg[2..]];
    }
}

public sealed class AdminAuthTests : IClassFixture<AuthEnabledFactory>
{
    private readonly AuthEnabledFactory _factory;

    public AdminAuthTests(AuthEnabledFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Anonymous_users_are_redirected_to_the_login_page()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });

        var response = await client.GetAsync("/Settings");

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/Login", response.Headers.Location!.OriginalString);

        // The health probe and the sync API stay reachable for phones and monitoring.
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/healthz")).StatusCode);
    }

    [Fact]
    public async Task Wrong_credentials_are_rejected_and_the_right_ones_sign_in()
    {
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = true,
            HandleCookies = true
        });

        var loginPage = await client.GetStringAsync("/Login");
        var token = ExtractAntiforgeryToken(loginPage);

        var failed = await client.PostAsync("/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Username"] = AuthEnabledFactory.User,
            ["Password"] = "wrong-password"
        }));

        Assert.Equal(HttpStatusCode.OK, failed.StatusCode);
        Assert.Contains("Invalid user name or password", await failed.Content.ReadAsStringAsync());

        token = ExtractAntiforgeryToken(await client.GetStringAsync("/Login"));

        var success = await client.PostAsync("/Login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Username"] = AuthEnabledFactory.User,
            ["Password"] = AuthEnabledFactory.Password
        }));

        Assert.Equal(HttpStatusCode.OK, success.StatusCode);
        Assert.Contains("Dashboard", await success.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_public_gallery_stays_anonymous()
    {
        using var client = _factory.CreateClient();

        var response = await client.GetAsync("/Gallery");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static string ExtractAntiforgeryToken(string html)
    {
        var match = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(match.Success, "The antiforgery token was not rendered on the page.");
        return match.Groups[1].Value;
    }
}

public sealed class GalleryTests : IClassFixture<GalleryFactory>
{
    private readonly GalleryFactory _factory;
    private readonly HttpClient _client;

    public GalleryTests(GalleryFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task Months_are_listed_newest_first_with_counts()
    {
        var page = await _client.GetStringAsync("/Gallery");

        // Month names are rendered in the server culture, so assert on the (culture-neutral) links.
        var november = page.IndexOf("month=11", StringComparison.Ordinal);
        var october = page.IndexOf("month=10", StringComparison.Ordinal);

        Assert.True(november >= 0, "The November link is missing.");
        Assert.True(october >= 0, "The October link is missing.");
        Assert.True(november < october, "Newer months must come first.");

        // The dot-directory and the .txt file are not media and must not be counted.
        Assert.Contains($"{GalleryFactory.NovemberFileCount} file(s)", page);
    }

    [Fact]
    public async Task A_month_shows_thumbnails_and_the_folder_filter()
    {
        var page = await _client.GetStringAsync("/Gallery/Month?year=2026&month=11");

        Assert.Contains("IMG_device.png", page);
        Assert.Contains("IMG_root.png", page);
        Assert.Contains("LucaPhone", page);
        Assert.DoesNotContain("notes.txt", page);

        var filtered = await _client.GetStringAsync("/Gallery/Month?year=2026&month=11&folder=LucaPhone");
        Assert.Contains("IMG_device.png", filtered);
        Assert.DoesNotContain("IMG_root.png", filtered);
    }

    [Fact]
    public async Task The_gallery_filters_months_by_target_subfolder()
    {
        var page = await _client.GetStringAsync("/Gallery?folder=LucaPhone");

        Assert.Contains("All folders", page);
        Assert.Contains("TestPhone", page);
        // LucaPhone has three November files and one October file; root and TestPhone files are excluded.
        Assert.Contains("3 file(s)", page);
        Assert.Contains("1 file(s)", page);
    }

    [Fact]
    public async Task A_month_can_be_filtered_to_one_device_or_the_root()
    {
        var testPhone = await _client.GetStringAsync("/Gallery/Month?year=2026&month=11&folder=TestPhone");
        Assert.Contains(GalleryFactory.TestPhoneFileName, testPhone);
        Assert.DoesNotContain(GalleryFactory.DeviceFileName, testPhone);
        Assert.DoesNotContain(GalleryFactory.RootFileName, testPhone);

        var rootToken = Uri.EscapeDataString(ArchiveBrowser.RootFolderToken);
        var root = await _client.GetStringAsync($"/Gallery/Month?year=2026&month=11&folder={rootToken}");
        Assert.Contains(GalleryFactory.RootFileName, root);
        Assert.DoesNotContain(GalleryFactory.DeviceFileName, root);
        Assert.DoesNotContain(GalleryFactory.TestPhoneFileName, root);
    }

    [Fact]
    public async Task Thumbnails_are_rendered_as_jpeg_and_cached()
    {
        var response = await _client.GetAsync("/gallery/thumb?path=2026/11/LucaPhone/IMG_device.png");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/jpeg", response.Content.Headers.ContentType?.MediaType);

        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.True(bytes.Length > 100, $"Expected JPEG bytes, got {bytes.Length}.");

        // Second request is served from the local cache.
        var cached = await _client.GetAsync("/gallery/thumb?path=2026/11/LucaPhone/IMG_device.png");
        Assert.Equal(HttpStatusCode.OK, cached.StatusCode);

        var cacheDirectory = Path.Combine(_factory.ArchiveRoot!, "..", "db", "thumbnails");
        Assert.True(Directory.Exists(cacheDirectory), "Thumbnails must be cached on local storage.");
        Assert.NotEmpty(Directory.GetFiles(cacheDirectory, "*.jpg"));
    }

    [Fact]
    public async Task Thumbnails_carry_an_etag_and_answer_304()
    {
        var first = await _client.GetAsync("/gallery/thumb?path=2026/11/LucaPhone/IMG_device.png");

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.NotNull(first.Headers.ETag);
        Assert.Contains("max-age", first.Headers.CacheControl?.ToString() ?? string.Empty);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/gallery/thumb?path=2026/11/LucaPhone/IMG_device.png");
        request.Headers.IfNoneMatch.Add(first.Headers.ETag!);

        var second = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NotModified, second.StatusCode);
    }

    [Fact]
    public async Task A_file_without_a_preview_is_not_decoded_twice()
    {
        var path = $"/gallery/thumb?path=2026/11/{GalleryFactory.BrokenPhotoFileName}";

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await _client.GetAsync(path)).StatusCode);

        // The failure is remembered on local storage, so the unreadable file is not read again.
        var cacheDirectory = Path.Combine(_factory.ArchiveRoot!, "..", "db", "thumbnails");
        Assert.NotEmpty(Directory.GetFiles(cacheDirectory, "*.none"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await _client.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task A_phone_sized_photo_is_downscaled_into_a_jpeg_thumbnail()
    {
        var response = await _client.GetAsync($"/gallery/thumb?path=2026/11/LucaPhone/{GalleryFactory.BigPhotoFileName}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/jpeg", response.Content.Headers.ContentType?.MediaType);

        // A 480 px thumbnail of a 4032×3024 photo must be small, not the original re-encoded.
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.True(bytes.Length is > 500 and < 200_000, $"Unexpected thumbnail size: {bytes.Length}.");

        using var codec = SkiaSharp.SKCodec.Create(new MemoryStream(bytes));
        Assert.NotNull(codec);
        Assert.Equal(480, Math.Max(codec!.Info.Width, codec.Info.Height));
        Assert.Equal(360, Math.Min(codec.Info.Width, codec.Info.Height));
    }

    [Fact]
    public async Task Exif_orientation_is_applied_to_the_thumbnail()
    {
        // 800×400 pixels tagged "rotate 90° CW" → the preview must be 240×480 portrait.
        var response = await _client.GetAsync($"/gallery/thumb?path=2026/11/LucaPhone/{GalleryFactory.RotatedPhotoFileName}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var bytes = await response.Content.ReadAsByteArrayAsync();
        using var codec = SkiaSharp.SKCodec.Create(new MemoryStream(bytes));
        Assert.NotNull(codec);
        Assert.Equal(240, codec!.Info.Width);
        Assert.Equal(480, codec.Info.Height);
    }

    [Fact]
    public async Task Files_can_be_downloaded_and_previewed_inline()
    {
        var attachment = await _client.GetAsync("/gallery/download?path=2026/11/IMG_root.png");
        Assert.Equal(HttpStatusCode.OK, attachment.StatusCode);
        Assert.Equal("image/png", attachment.Content.Headers.ContentType?.MediaType);
        Assert.NotNull(attachment.Content.Headers.ContentDisposition);
        Assert.Equal("attachment", attachment.Content.Headers.ContentDisposition!.DispositionType);

        var inline = await _client.GetAsync("/gallery/download?inline=true&path=2026/11/IMG_root.png");
        Assert.Equal(HttpStatusCode.OK, inline.StatusCode);
        Assert.Null(inline.Content.Headers.ContentDisposition);
        Assert.True((await inline.Content.ReadAsByteArrayAsync()).Length > 0);
    }

    [Theory]
    [InlineData("../appsettings.json")]
    [InlineData("..%2F..%2Fappsettings.json")]
    [InlineData(".staging/half-written.png")]
    [InlineData("2026/11/notes.txt")]
    [InlineData("/etc/passwd")]
    public async Task Paths_outside_the_archive_are_refused(string path)
    {
        var thumb = await _client.GetAsync($"/gallery/thumb?path={Uri.EscapeDataString(path)}");
        var download = await _client.GetAsync($"/gallery/download?path={Uri.EscapeDataString(path)}");

        Assert.True(
            thumb.StatusCode == HttpStatusCode.NotFound,
            $"thumb {thumb.StatusCode} ({thumb.Headers.Location}): {await thumb.Content.ReadAsStringAsync()}");
        Assert.True(
            download.StatusCode == HttpStatusCode.NotFound,
            $"download {download.StatusCode} ({download.Headers.Location}): {await download.Content.ReadAsStringAsync()}");
    }

    [Fact]
    public async Task Unknown_months_render_an_empty_page()
    {
        var response = await _client.GetAsync("/Gallery/Month?year=2026&month=1");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Nothing in this folder", await response.Content.ReadAsStringAsync());
    }
}

/// <summary>Gallery whose configuration hides the <c>OldPhone</c> target folder.</summary>
public sealed class GalleryExclusionFactory : FamilyPhotoSyncAppFactory
{
    public const string KeptFileName = "IMG_keep.png";
    public const string HiddenFileName = "IMG_old.png";

    // 1×1 PNG.
    private const string OnePixelPng =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    public GalleryExclusionFactory()
        : base(requireAdminAuth: false, useLocalArchive: true)
    {
        WriteFile(Path.Combine(ArchiveRoot!, "2026", "11", "LucaPhone", KeptFileName));
        WriteFile(Path.Combine(ArchiveRoot!, "2026", "11", "OldPhone", HiddenFileName));
        WriteFile(Path.Combine(ArchiveRoot!, "2026", "12", "OldPhone", HiddenFileName));
    }

    protected override void ConfigureAdditionalSettings(Dictionary<string, string?> settings) =>
        settings["Gallery:ExcludedFolders:0"] = "OldPhone";

    private static void WriteFile(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Convert.FromBase64String(OnePixelPng));
    }
}

public sealed class GalleryExclusionTests : IClassFixture<GalleryExclusionFactory>
{
    private readonly HttpClient _client;

    public GalleryExclusionTests(GalleryExclusionFactory factory) => _client = factory.CreateClient();

    [Fact]
    public async Task Excluded_folders_are_not_counted_listed_or_offered_as_a_filter()
    {
        var page = await _client.GetStringAsync("/Gallery");

        Assert.Contains("1 file(s)", page);
        Assert.DoesNotContain("OldPhone", page);

        // December only holds files of the hidden folder, so the month disappears too.
        Assert.DoesNotContain("month=12", page);
    }

    [Fact]
    public async Task A_month_page_hides_the_excluded_files()
    {
        var november = await _client.GetStringAsync("/Gallery/Month?year=2026&month=11");
        Assert.Contains(GalleryExclusionFactory.KeptFileName, november);
        Assert.DoesNotContain(GalleryExclusionFactory.HiddenFileName, november);

        var december = await _client.GetStringAsync("/Gallery/Month?year=2026&month=12");
        Assert.Contains("Nothing in this folder", december);
    }

    [Fact]
    public async Task Files_below_an_excluded_folder_are_not_served()
    {
        var thumb = await _client.GetAsync("/gallery/thumb?path=2026/11/OldPhone/IMG_old.png");
        var download = await _client.GetAsync("/gallery/download?path=2026/12/OldPhone/IMG_old.png");

        Assert.Equal(HttpStatusCode.NotFound, thumb.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, download.StatusCode);
    }
}

