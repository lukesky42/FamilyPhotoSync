using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using FamilyPhotoSync.Core.Data;
using FamilyPhotoSync.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace FamilyPhotoSync.Tests;

/// <summary>Per-device full NAS target path: device settings API and upload routing.</summary>
public sealed class DeviceTargetTests : IClassFixture<WritableArchiveFactory>
{
    private const string DeviceTokenHeader = FamilyPhotoSync.Server.Api.SyncApi.DeviceTokenHeader;

    private readonly WritableArchiveFactory _factory;
    private readonly HttpClient _client;

    public DeviceTargetTests(WritableArchiveFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task The_settings_endpoint_sets_reports_and_clears_the_nas_root()
    {
        var devices = _factory.GetService<IAndroidDeviceService>();
        var enrollment = await devices.CreateAsync("SettingsPhone", "Pixel", retentionDaysOverride: null);
        var target = @"\\192.168.1.50\FamilyPhotos\Luca";

        using (var request = JsonRequest("/api/sync/settings", new { targetNasRoot = target }, enrollment.Token))
        {
            var response = await _client.SendAsync(request);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("updated", payload.RootElement.GetProperty("status").GetString());
            Assert.Equal(target, payload.RootElement.GetProperty("targetNasRootEffective").GetString());
        }

        var stored = await devices.GetAsync(enrollment.DeviceId);
        Assert.Equal(target, stored!.TargetNasRoot);

        using (var request = new HttpRequestMessage(HttpMethod.Get, "/api/sync/policy"))
        {
            request.Headers.Add(DeviceTokenHeader, enrollment.Token);
            var response = await _client.SendAsync(request);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal(target, payload.RootElement.GetProperty("targetNasRoot").GetString());
            Assert.Equal(target, payload.RootElement.GetProperty("targetNasRootEffective").GetString());
        }

        using (var request = JsonRequest("/api/sync/settings", new { targetNasRoot = "" }, enrollment.Token))
        {
            var response = await _client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        stored = await devices.GetAsync(enrollment.DeviceId);
        Assert.Null(stored!.TargetNasRoot);
    }

    [Fact]
    public async Task The_settings_endpoint_rejects_a_relative_path()
    {
        var devices = _factory.GetService<IAndroidDeviceService>();
        var enrollment = await devices.CreateAsync("RelativePathPhone", "Pixel", retentionDaysOverride: null);

        using var request = JsonRequest("/api/sync/settings", new { targetNasRoot = @"FamilyPhotos\Luca" }, enrollment.Token);
        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("UNC", await response.Content.ReadAsStringAsync());

        var stored = await devices.GetAsync(enrollment.DeviceId);
        Assert.Null(stored!.TargetNasRoot);
    }

    [Fact]
    public async Task Uploads_follow_the_device_specific_nas_root()
    {
        var customRoot = Path.Combine(_factory.ArchiveRoot!, "CustomRoot");
        var devices = _factory.GetService<IAndroidDeviceService>();
        var enrollment = await devices.CreateAsync(new DeviceUpsert(
            Name: "CustomRootPhone",
            PlatformLabel: "Pixel",
            TargetSubfolder: "LucaPhone",
            RetentionDaysOverride: null,
            IsEnabled: true,
            ScheduleEnabled: false,
            ScheduleFrequency: ScheduleFrequency.Daily,
            ScheduleHour: 2,
            ScheduleMinute: 0,
            ScheduleDayOfWeek: 0,
            TargetNasRoot: customRoot));

        var bytes = "custom-root-bytes"u8.ToArray();
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/sync/upload")
        {
            Content = new ByteArrayContent(bytes)
        };
        request.Headers.Add(DeviceTokenHeader, enrollment.Token);
        request.Headers.Add("X-File-Name", "IMG_custom.jpg");
        request.Headers.Add("X-Sha256", sha);
        request.Headers.Add("X-Captured-Utc", "2026-11-29T10:00:00");

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var stored = Assert.Single(Directory.EnumerateFiles(customRoot, "IMG_custom.jpg", SearchOption.AllDirectories));
        Assert.Contains(Path.Combine("2026", "11"), stored);
        Assert.Contains("LucaPhone", stored);
    }

    private static HttpRequestMessage JsonRequest(string path, object body, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Add(DeviceTokenHeader, token);
        return request;
    }
}
