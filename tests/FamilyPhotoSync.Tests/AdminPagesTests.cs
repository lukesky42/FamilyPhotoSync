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
    public async Task Smtp_settings_can_be_saved_without_touching_the_nas_form()
    {
        var page = await _client.GetStringAsync("/Settings");
        var token = ExtractAntiforgeryToken(page);

        var response = await _client.PostAsync("/Settings?handler=SaveSmtp", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Smtp.Host"] = "smtp.family.test",
            ["Smtp.Port"] = "465",
            ["Smtp.UseSslOnConnect"] = "true",
            ["Smtp.Username"] = "digest@family.test",
            ["Smtp.FromAddress"] = "digest@family.test",
            ["Smtp.FromDisplayName"] = "FamilyPhotoSync",
            ["Smtp.ToAddresses"] = "family@family.test; partner@family.test"
        }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var smtp = _factory.GetService<ISmtpSettingsProvider>();
        var options = await smtp.GetOptionsAsync();

        Assert.Equal("smtp.family.test", options.Host);
        Assert.Equal(465, options.Port);
        Assert.True(options.UseSslOnConnect);
        Assert.Equal("digest@family.test", options.FromAddress);
        Assert.Equal(new[] { "family@family.test", "partner@family.test" }, options.ToAddresses);
    }

    [Fact]
    public async Task Saving_one_settings_form_does_not_wipe_the_other()
    {
        var token = ExtractAntiforgeryToken(await _client.GetStringAsync("/Settings"));

        await _client.PostAsync("/Settings?handler=SaveSmtp", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Smtp.Host"] = "smtp.keep.test",
            ["Smtp.Port"] = "587",
            ["Smtp.FromAddress"] = "keep@family.test",
            ["Smtp.ToAddresses"] = "keep@family.test"
        }));

        token = ExtractAntiforgeryToken(await _client.GetStringAsync("/Settings"));

        await _client.PostAsync("/Settings?handler=SaveNas", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Nas.Host"] = "192.168.1.77",
            ["Nas.ShareName"] = "FamilyPhotos",
            ["Nas.Username"] = "photosync_svc",
            ["Nas.ReconnectOnFailure"] = "true",
            ["Nas.HealthCheckIntervalMinutes"] = "15"
        }));

        var smtp = await _factory.GetService<ISmtpSettingsProvider>().GetOptionsAsync();
        var nas = await _factory.GetService<INasSettingsProvider>().GetConnectionSettingsAsync();

        Assert.Equal("smtp.keep.test", smtp.Host);
        Assert.Equal("keep@family.test", smtp.FromAddress);
        Assert.Equal("192.168.1.77", nas.Host);
        Assert.Equal("FamilyPhotos", nas.ShareName);
    }

    [Fact]
    public async Task Smtp_settings_can_be_cleared()
    {
        var token = ExtractAntiforgeryToken(await _client.GetStringAsync("/Settings"));

        // Empty host/recipients is the supported way to disable mail delivery from the UI.
        var response = await _client.PostAsync("/Settings?handler=SaveSmtp", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Smtp.Host"] = "",
            ["Smtp.Port"] = "587",
            ["Smtp.FromAddress"] = "",
            ["Smtp.ToAddresses"] = ""
        }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var smtp = await _factory.GetService<ISmtpSettingsProvider>().GetOptionsAsync();
        Assert.Equal(string.Empty, smtp.Host);
        Assert.Empty(smtp.ToAddresses);
    }

    [Fact]
    public async Task Public_base_url_drives_the_qr_code_address()
    {
        var token = ExtractAntiforgeryToken(await _client.GetStringAsync("/Settings"));

        var response = await _client.PostAsync("/Settings?handler=SaveServerUrl", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["ServerUrl.Url"] = "http://192.168.1.50:5080/"
        }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var provider = _factory.GetService<IServerUrlSettingsProvider>();
        Assert.Equal("http://192.168.1.50:5080", await provider.GetPublicBaseUrlAsync());

        var devicesPage = await _client.GetStringAsync("/Devices");
        Assert.Contains("http://192.168.1.50:5080", devicesPage);
        Assert.DoesNotContain("not reachable from a phone", devicesPage);
    }

    [Fact]
    public async Task Invalid_public_base_url_is_rejected()
    {
        var provider = _factory.GetService<IServerUrlSettingsProvider>();
        await provider.SavePublicBaseUrlAsync(null);

        var token = ExtractAntiforgeryToken(await _client.GetStringAsync("/Settings"));

        var response = await _client.PostAsync("/Settings?handler=SaveServerUrl", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["ServerUrl.Url"] = "not-a-url"
        }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("absolute http(s) URL", await response.Content.ReadAsStringAsync());
        Assert.Null(await provider.GetPublicBaseUrlAsync());
    }

    [Fact]
    public async Task Device_can_be_enrolled_from_the_admin_ui()
    {
        var page = await _client.GetStringAsync("/Devices/Edit");
        var token = ExtractAntiforgeryToken(page);

        var response = await _client.PostAsync("/Devices/Edit", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Form.Id"] = "0",
            ["Form.Name"] = "EnrolledFromUi",
            ["Form.PlatformLabel"] = "Samsung Galaxy S23",
            ["Form.TargetSubfolder"] = "Family/Enrolled",
            ["Form.TargetNasRoot"] = @"\\192.168.1.50\FamilyPhotos\UI",
            ["Form.ScheduleEnabled"] = "true",
            ["Form.ScheduleFrequency"] = "Weekly",
            ["Form.ScheduleDayOfWeek"] = "3",
            ["Form.ScheduleHour"] = "4",
            ["Form.ScheduleMinute"] = "45",
            ["Form.IsEnabled"] = "true"
        }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var devices = await _factory.GetService<IAndroidDeviceService>().ListAsync();
        var device = Assert.Single(devices, d => d.Name == "EnrolledFromUi");

        Assert.Equal("Family/Enrolled", device.TargetSubfolder);
        Assert.Equal(@"\\192.168.1.50\FamilyPhotos\UI", device.TargetNasRoot);
        Assert.True(device.ScheduleEnabled);
        Assert.Equal(FamilyPhotoSync.Core.Data.ScheduleFrequency.Weekly, device.ScheduleFrequency);
        Assert.Equal(3, device.ScheduleDayOfWeek);
        Assert.Equal(4, device.ScheduleHour);
        Assert.Equal(45, device.ScheduleMinute);
    }

    [Fact]
    public async Task Device_target_folder_defaults_to_the_name_and_accepts_the_month_root()
    {
        var page = await _client.GetStringAsync("/Devices/Edit");
        var token = ExtractAntiforgeryToken(page);

        await _client.PostAsync("/Devices/Edit", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Form.Id"] = "0",
            ["Form.Name"] = "RootPhone",
            ["Form.PlatformLabel"] = "Pixel",
            ["Form.TargetSubfolder"] = "/",
            ["Form.IsEnabled"] = "true"
        }));

        var devices = await _factory.GetService<IAndroidDeviceService>().ListAsync();
        var device = Assert.Single(devices, d => d.Name == "RootPhone");

        Assert.Equal(string.Empty, device.TargetSubfolder);
    }

    [Fact]
    public async Task Editing_a_month_root_device_keeps_it_at_the_root()
    {
        var devices = _factory.GetService<IAndroidDeviceService>();
        var enrollment = await devices.CreateAsync(new DeviceUpsert(
            Name: "RootEditPhone",
            PlatformLabel: "Pixel",
            TargetSubfolder: "/",
            RetentionDaysOverride: null,
            IsEnabled: true,
            ScheduleEnabled: false,
            ScheduleFrequency: FamilyPhotoSync.Core.Data.ScheduleFrequency.Daily,
            ScheduleHour: 2,
            ScheduleMinute: 0,
            ScheduleDayOfWeek: 0));

        var page = await _client.GetStringAsync($"/Devices/Edit?id={enrollment.DeviceId}");
        var token = ExtractAntiforgeryToken(page);

        var response = await _client.PostAsync("/Devices/Edit", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Form.Id"] = enrollment.DeviceId.ToString(),
            ["Form.Name"] = "RootEditPhone",
            ["Form.PlatformLabel"] = "Pixel",
            ["Form.TargetSubfolder"] = "",
            ["Form.StoreInMonthRoot"] = "true",
            ["Form.IsEnabled"] = "true"
        }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var device = await devices.GetAsync(enrollment.DeviceId);
        Assert.Equal(string.Empty, device!.TargetSubfolder);
    }

    [Fact]
    public async Task Device_enrolment_rejects_an_invalid_nas_path()
    {
        var page = await _client.GetStringAsync("/Devices/Edit");
        var token = ExtractAntiforgeryToken(page);

        var response = await _client.PostAsync("/Devices/Edit", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Form.Id"] = "0",
            ["Form.Name"] = "BadNasPathPhone",
            ["Form.PlatformLabel"] = "Pixel",
            ["Form.TargetNasRoot"] = @"FamilyPhotos\Luca",
            ["Form.IsEnabled"] = "true"
        }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("NAS target path is invalid", await response.Content.ReadAsStringAsync());

        var devices = await _factory.GetService<IAndroidDeviceService>().ListAsync();
        Assert.DoesNotContain(devices, d => d.Name == "BadNasPathPhone");
    }

    [Fact]
    public async Task Device_enrolment_validates_the_name()
    {
        var page = await _client.GetStringAsync("/Devices/Edit");
        var token = ExtractAntiforgeryToken(page);

        var response = await _client.PostAsync("/Devices/Edit", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Form.Id"] = "0",
            ["Form.Name"] = "",
            ["Form.PlatformLabel"] = "POCO"
        }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("device name is required", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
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
            ["Form.TargetSubfolder"] = "Family/Luca",
            ["Form.SourceKeepDays"] = "12",
            ["Form.IncludeSubdirectories"] = "true",
            ["Form.PostIngestAction"] = "KeepSource",
            ["Form.IsEnabled"] = "true"
        }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSync.Core.Data.FamilyPhotoSyncDbContext>();
        var mapping = await db.StagingMappings.SingleAsync(m => m.Name == "CameraImport");

        Assert.Equal("CameraImport", mapping.TargetDeviceLabel);
        Assert.Equal("Family/Luca", mapping.TargetSubfolder);
        Assert.Equal(12, mapping.SourceKeepDays);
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

    [Fact]
    public async Task Mapping_with_a_traversal_archive_folder_is_rejected()
    {
        var page = await _client.GetStringAsync("/Mappings/Edit");
        var token = ExtractAntiforgeryToken(page);

        await _client.PostAsync("/Mappings/Edit", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["Form.Id"] = "0",
            ["Form.Name"] = "TraversalTarget",
            ["Form.SourceLocalPath"] = @"C:\PhotoSyncStaging\Mapped",
            ["Form.TargetNasRoot"] = @"\\192.168.1.50\FamilyPhotos",
            ["Form.TargetDeviceLabel"] = "Mapped",
            ["Form.TargetSubfolder"] = "../outside",
            ["Form.IncludeSubdirectories"] = "false",
            ["Form.PostIngestAction"] = "KeepSource",
            ["Form.IsEnabled"] = "true"
        }));

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSync.Core.Data.FamilyPhotoSyncDbContext>();
        Assert.False(await db.StagingMappings.AnyAsync(m => m.Name == "TraversalTarget"));
    }

    [Fact]
    public async Task Delete_only_on_a_keep_source_mapping_reports_why_nothing_was_deleted()
    {
        int mappingId;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSync.Core.Data.FamilyPhotoSyncDbContext>();
            var mapping = new FamilyPhotoSync.Core.Data.StagingMapping
            {
                Name = "KeepSourceDeleteOnly",
                SourceLocalPath = @"C:\PhotoSyncStaging\Keep",
                TargetNasRoot = @"\\192.168.1.50\FamilyPhotos",
                TargetDeviceLabel = "Keep",
                PostIngestAction = FamilyPhotoSync.Core.Data.PostIngestAction.KeepSource,
                CreatedUtc = DateTime.UtcNow
            };

            db.StagingMappings.Add(mapping);
            await db.SaveChangesAsync();
            mappingId = mapping.Id;
        }

        var page = await _client.GetStringAsync("/Mappings");
        Assert.Contains("Delete only", page, StringComparison.OrdinalIgnoreCase);
        var token = ExtractAntiforgeryToken(page);

        var response = await _client.PostAsync(
            $"/Mappings?handler=DeleteOnly&id={mappingId}",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("keeps its source files", html, StringComparison.OrdinalIgnoreCase);
    }

    private static string ExtractAntiforgeryToken(string html)
    {
        var match = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
        Assert.True(match.Success, "The antiforgery token was not rendered on the page.");
        return match.Groups[1].Value;
    }
}

