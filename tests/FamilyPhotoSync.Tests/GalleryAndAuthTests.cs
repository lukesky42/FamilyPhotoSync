using System.Net;
using System.Text.RegularExpressions;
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

    // 1×1 PNG.
    private const string OnePixelPngBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    public GalleryFactory()
        : base(requireAdminAuth: false, useLocalArchive: true)
    {
        var root = ArchiveRoot!;
        WriteFile(Path.Combine(root, "2026", "11", "LucaPhone", DeviceFileName));
        WriteFile(Path.Combine(root, "2026", "11", RootFileName));
        WriteFile(Path.Combine(root, "2026", "10", "LucaPhone", "IMG_october.png"));
        // Must never be served: staging area and non-media files.
        WriteFile(Path.Combine(root, ".staging", "half-written.png"));
        File.WriteAllText(Path.Combine(root, "2026", "11", "notes.txt"), "not media");
    }

    private static void WriteFile(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, Convert.FromBase64String(OnePixelPngBase64));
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
        Assert.Contains("2 file(s)", page);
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

