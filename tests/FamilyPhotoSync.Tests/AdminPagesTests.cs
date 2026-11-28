using System.Net;
using System.Text.RegularExpressions;
using FamilyPhotoSync.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FamilyPhotoSync.Tests;

public sealed class AdminPagesTests : IClassFixture<FamilyPhotoSyncAppFactory>
{
    private readonly FamilyPhotoSyncAppFactory _factory;
    private readonly HttpClient _client;

    public AdminPagesTests(FamilyPhotoSyncAppFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions
        {
            HandleCookies = true,
            AllowAutoRedirect = true
        });
    }

    [Fact]
    public async Task Settings_store_the_nas_password_encrypted_and_masked()
    {
        var page = await _client.GetStringAsync("/Settings");
        var token = ExtractAntiforgeryToken(page);

        var response = await _client.PostAsync("/Settings?handler=SaveNas", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Nas.Host"] = "192.168.1.99",
            ["Nas.ShareName"] = "Photos",
            ["Nas.Domain"] = "WORKGROUP",
            ["Nas.Username"] = "photosync_svc",
            ["Nas.NewPassword"] = "sup3r-secret-value",
            ["Nas.ReconnectOnFailure"] = "true",
            ["Nas.HealthCheckIntervalMinutes"] = "10"
        }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var settings = _factory.GetService<INasSettingsProvider>();
        var connection = await settings.GetConnectionSettingsAsync();
        Assert.Equal("192.168.1.99", connection.Host);
        Assert.Equal("Photos", connection.ShareName);
        Assert.Equal("sup3r-secret-value", connection.Password);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSync.Core.Data.FamilyPhotoSyncDbContext>();
        var stored = await db.AppSettings.SingleAsync(s => s.Key == SettingKeys.NasPasswordProtected);
        Assert.DoesNotContain("sup3r-secret-value", stored.Value);

        var refreshed = await _client.GetStringAsync("/Settings");
        Assert.Contains("192.168.1.99", refreshed);
        Assert.DoesNotContain("sup3r-secret-value", refreshed);
    }

    [Fact]
    public async Task Settings_reject_a_mapped_drive_share_in_production_rules()
    {
        // ShareName must not smuggle a drive letter into the UNC root.
        var page = await _client.GetStringAsync("/Settings");
        var token = ExtractAntiforgeryToken(page);

        await _client.PostAsync("/Settings?handler=SaveNas", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Nas.Host"] = @"Z:",
            ["Nas.ShareName"] = "FamilyPhotos",
            ["Nas.Username"] = "svc",
            ["Nas.ReconnectOnFailure"] = "true",
            ["Nas.HealthCheckIntervalMinutes"] = "15"
        }));

        var settings = _factory.GetService<INasSettingsProvider>();
        var view = await settings.GetViewAsync();

        Assert.NotNull(view.ValidationError);
        Assert.Contains("host", view.ValidationError, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Mapping_can_be_created_from_the_admin_ui()
    {
        var page = await _client.GetStringAsync("/Mappings/Edit");
        var token = ExtractAntiforgeryToken(page);

        var response = await _client.PostAsync("/Mappings/Edit", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Form.Id"] = "0",
            ["Form.Name"] = "CameraImport",
            ["Form.SourceLocalPath"] = @"C:\PhotoSyncStaging\Camera",
            ["Form.TargetNasRoot"] = @"\\192.168.1.50\FamilyPhotos",
            ["Form.TargetDeviceLabel"] = "CameraImport",
            ["Form.IncludeSubdirectories"] = "true",
            ["Form.PostIngestAction"] = "KeepSource",
            ["Form.IsEnabled"] = "true"
        }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSync.Core.Data.FamilyPhotoSyncDbContext>();
        var mapping = await db.StagingMappings.SingleAsync(m => m.Name == "CameraImport");

        Assert.Equal("CameraImport", mapping.TargetDeviceLabel);
        Assert.Equal(FamilyPhotoSync.Core.Data.PostIngestAction.KeepSource, mapping.PostIngestAction);
        Assert.True(mapping.IsEnabled);
    }

    [Fact]
    public async Task Mapping_with_a_relative_target_is_rejected()
    {
        var page = await _client.GetStringAsync("/Mappings/Edit");
        var token = ExtractAntiforgeryToken(page);

        await _client.PostAsync("/Mappings/Edit", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Form.Id"] = "0",
            ["Form.Name"] = "RelativeTarget",
            ["Form.SourceLocalPath"] = @"C:\PhotoSyncStaging\Mapped",
            ["Form.TargetNasRoot"] = @"FamilyPhotos\2026",
            ["Form.TargetDeviceLabel"] = "Mapped",
            ["Form.IncludeSubdirectories"] = "false",
            ["Form.PostIngestAction"] = "KeepSource",
            ["Form.IsEnabled"] = "true"
        }));

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSync.Core.Data.FamilyPhotoSyncDbContext>();
        Assert.False(await db.StagingMappings.AnyAsync(m => m.Name == "RelativeTarget"));
    }

    private static string ExtractAntiforgeryToken(string html)
    {
        var match = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(match.Success, "The antiforgery token was not rendered on the page.");
        return match.Groups[1].Value;
    }
}
