using System.Net;
using System.Net.Http.Json;
using FamilyPhotoSync.Core.Data;
using FamilyPhotoSync.Core.Email;
using FamilyPhotoSync.Core.Options;
using FamilyPhotoSync.Core.Services;
using FamilyPhotoSync.Core.Smb;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace FamilyPhotoSync.Tests;

/// <summary>Records the mails a test server would have sent instead of opening an SMTP connection.</summary>
public sealed class RecordingEmailSender : IEmailSender
{
    private readonly List<SentEmail> _sent = [];

    public IReadOnlyList<SentEmail> Sent
    {
        get
        {
            lock (_sent)
            {
                return _sent.ToList();
            }
        }
    }

    public Task SendAsync(
        SmtpOptions options,
        string subject,
        string htmlBody,
        string textBody,
        CancellationToken cancellationToken = default)
    {
        lock (_sent)
        {
            _sent.Add(new SentEmail(subject, htmlBody, textBody));
        }

        return Task.CompletedTask;
    }
}

public sealed record SentEmail(string Subject, string HtmlBody, string TextBody);

public sealed class FakeSmbSessionManager : ISmbSessionManager
{
    public bool Connected { get; set; }

    public bool SupportsCredentialBinding => false;

    public Task<SmbConnectionResult> EnsureConnectedAsync(SmbConnectionSettings settings, CancellationToken cancellationToken = default) =>
        Task.FromResult(Connected ? SmbConnectionResult.Ok() : SmbConnectionResult.Fail("The NAS share is offline (test double)."));

    public Task<SmbConnectionResult> VerifyWriteAccessAsync(SmbConnectionSettings settings, CancellationToken cancellationToken = default) =>
        EnsureConnectedAsync(settings, cancellationToken);

    public Task DisconnectAsync(SmbConnectionSettings settings, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}

public class FamilyPhotoSyncAppFactory : WebApplicationFactory<Program>
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"fps-app-{Guid.NewGuid():N}");
    private readonly bool _requireAdminAuth;
    private readonly bool _configureSmtp;
    private readonly string? _archiveRoot;

    public FamilyPhotoSyncAppFactory()
        : this(requireAdminAuth: false, useLocalArchive: false)
    {
    }

    protected FamilyPhotoSyncAppFactory(bool requireAdminAuth, bool useLocalArchive, bool configureSmtp = false)
    {
        _requireAdminAuth = requireAdminAuth;
        _configureSmtp = configureSmtp;
        _archiveRoot = useLocalArchive ? Path.Combine(_root, "archive") : null;

        if (_archiveRoot is not null)
        {
            Directory.CreateDirectory(_archiveRoot);
            Smb.Connected = true;
        }
    }

    public FakeSmbSessionManager Smb { get; } = new();

    /// <summary>Mails captured instead of being sent through SMTP.</summary>
    public RecordingEmailSender Emails { get; } = new();

    public string? ArchiveRoot => _archiveRoot;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(_root);

        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["Server:DatabaseDirectory"] = Path.Combine(_root, "db"),
                ["Server:DataProtectionKeyDirectory"] = Path.Combine(_root, "keys"),
                ["AssetStorage:AllowNonUncTargets"] = "true",
                ["NasSmbPolicy:Host"] = "192.168.1.50",
                ["NasSmbPolicy:ShareName"] = "FamilyPhotos",
                ["NasSmbPolicy:Username"] = "photosync_svc",
                ["NasSmbPolicy:Password"] = "test-password",
                ["StagingIngest:Mappings:0:IsEnabled"] = "false",
                ["StagingIngest:Mappings:1:IsEnabled"] = "false",
                ["Digest:Enabled"] = "false",
                ["AdminAuth:Username"] = _requireAdminAuth ? "admin" : string.Empty,
                ["AdminAuth:Password"] = _requireAdminAuth ? "test-password" : string.Empty
            };

            if (_archiveRoot is not null)
            {
                settings["NasSmbPolicy:LocalMountPath"] = _archiveRoot;
            }

            if (_configureSmtp)
            {
                settings["Digest:NotifyOnSync"] = "true";
                settings["Smtp:Host"] = "smtp.family.test";
                settings["Smtp:Port"] = "587";
                settings["Smtp:FromAddress"] = "photosync@family.test";
                settings["Smtp:ToAddresses:0"] = "family@family.test";
            }

            ConfigureAdditionalSettings(settings);

            configuration.AddInMemoryCollection(settings);
        });

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<ISmbSessionManager>();
            services.AddSingleton<ISmbSessionManager>(Smb);

            // Never open an SMTP connection from a test.
            services.RemoveAll<IEmailSender>();
            services.AddSingleton<IEmailSender>(Emails);
        });
    }

    public T GetService<T>() where T : notnull => Services.GetRequiredService<T>();

    /// <summary>Hook for fixtures that need extra configuration keys on top of the defaults.</summary>
    protected virtual void ConfigureAdditionalSettings(Dictionary<string, string?> settings)
    {
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (!disposing)
        {
            return;
        }

        // SQLite pools connections; clear them so the file handle is released before deletion.
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (Directory.Exists(_root))
                {
                    Directory.Delete(_root, recursive: true);
                }

                return;
            }
            catch (IOException)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                Thread.Sleep(150);
            }
            catch (UnauthorizedAccessException)
            {
                return;
            }
        }
    }
}

public sealed class SyncApiTests : IClassFixture<FamilyPhotoSyncAppFactory>
{
    private const string DeviceTokenHeader = FamilyPhotoSync.Server.Api.SyncApi.DeviceTokenHeader;

    private readonly FamilyPhotoSyncAppFactory _factory;
    private readonly HttpClient _client;

    public SyncApiTests(FamilyPhotoSyncAppFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    private async Task<(int DeviceId, string Token)> EnrollDeviceAsync(string name)
    {
        var devices = _factory.GetService<IAndroidDeviceService>();
        var enrollment = await devices.CreateAsync(name, "Test device", retentionDaysOverride: null);
        return (enrollment.DeviceId, enrollment.Token);
    }

    [Fact]
    public async Task Policy_rejects_missing_token()
    {
        var response = await _client.GetAsync("/api/sync/policy");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Heartbeat_returns_the_device_policy()
    {
        var (_, token) = await EnrollDeviceAsync("HeartbeatPhone");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/sync/heartbeat");
        request.Headers.Add(DeviceTokenHeader, token);
        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var payload = await response.Content.ReadFromJsonAsync<HeartbeatPayload>();
        Assert.NotNull(payload);
        Assert.Equal("HeartbeatPhone", payload!.DeviceName);
        Assert.True(payload.RetentionDays > 0);
    }

    [Fact]
    public async Task Verify_reports_missing_assets()
    {
        var (_, token) = await EnrollDeviceAsync("VerifyPhone");

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/sync/verify?sha256={new string('b', 64)}");
        request.Headers.Add(DeviceTokenHeader, token);
        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var payload = await response.Content.ReadFromJsonAsync<VerifyPayload>();
        Assert.False(payload!.Exists);
    }

    [Fact]
    public async Task Upload_requires_a_file_name_header()
    {
        var (_, token) = await EnrollDeviceAsync("NoNamePhone");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/sync/upload")
        {
            Content = new ByteArrayContent("data"u8.ToArray())
        };
        request.Headers.Add(DeviceTokenHeader, token);

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Upload_returns_503_when_the_nas_is_offline()
    {
        var (_, token) = await EnrollDeviceAsync("OfflineNasPhone");
        _factory.Smb.Connected = false;

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/sync/upload")
        {
            Content = new ByteArrayContent("data"u8.ToArray())
        };
        request.Headers.Add(DeviceTokenHeader, token);
        request.Headers.Add("X-File-Name", "IMG_0100.jpg");
        request.Headers.Add("X-Sha256", new string('c', 64));

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("nasUnavailable", body);
    }

    [Fact]
    public async Task Policy_exposes_the_per_device_schedule_and_target()
    {
        var devices = _factory.GetService<IAndroidDeviceService>();
        var enrollment = await devices.CreateAsync(new DeviceUpsert(
            Name: "ScheduledPhone",
            PlatformLabel: "Pixel",
            TargetSubfolder: "Family/Scheduled",
            RetentionDaysOverride: 21,
            IsEnabled: true,
            ScheduleEnabled: true,
            ScheduleFrequency: FamilyPhotoSync.Core.Data.ScheduleFrequency.Weekly,
            ScheduleHour: 3,
            ScheduleMinute: 30,
            ScheduleDayOfWeek: 5));

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/sync/policy");
        request.Headers.Add(DeviceTokenHeader, enrollment.Token);
        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var document = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;

        Assert.Equal("ScheduledPhone", root.GetProperty("deviceName").GetString());
        Assert.Equal(21, root.GetProperty("retentionDays").GetInt32());

        var schedule = root.GetProperty("schedule");
        Assert.True(schedule.GetProperty("enabled").GetBoolean());
        Assert.Equal("Weekly", schedule.GetProperty("frequency").GetString());
        Assert.Equal(3, schedule.GetProperty("hour").GetInt32());
        Assert.Equal(30, schedule.GetProperty("minute").GetInt32());
        Assert.Equal(5, schedule.GetProperty("dayOfWeek").GetInt32());

        var stored = await devices.GetAsync(enrollment.DeviceId);
        Assert.Equal("Family/Scheduled", stored!.TargetSubfolder);
    }

    [Fact]
    public async Task Dashboard_renders()
    {
        var response = await _client.GetAsync("/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Dashboard", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Health_endpoint_reports_degraded_when_nas_is_offline()
    {
        _factory.Smb.Connected = false;

        var response = await _client.GetAsync("/healthz");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task Report_is_accepted_without_smtp_and_sends_nothing()
    {
        var (_, token) = await EnrollDeviceAsync("QuietReportPhone");

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/sync/report")
        {
            Content = JsonContent.Create(new { scanned = 2, uploaded = 0, duplicated = 2, failed = 0 })
        };
        request.Headers.Add(DeviceTokenHeader, token);

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("skipped", await response.Content.ReadAsStringAsync());
        Assert.Empty(_factory.Emails.Sent);
    }

    private sealed record HeartbeatPayload(string DeviceName, bool Enabled, int RetentionDays);

    private sealed record VerifyPayload(bool Exists);
}

/// <summary>Test server with SMTP configured and the real mailer replaced by a recorder.</summary>
public sealed class SyncReportFactory : FamilyPhotoSyncAppFactory
{
    public SyncReportFactory()
        : base(requireAdminAuth: false, useLocalArchive: true, configureSmtp: true)
    {
    }
}

public sealed class SyncReportTests : IClassFixture<SyncReportFactory>
{
    private const string DeviceTokenHeader = FamilyPhotoSync.Server.Api.SyncApi.DeviceTokenHeader;

    // 1×1 PNG.
    private const string OnePixelPng =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    private readonly SyncReportFactory _factory;
    private readonly HttpClient _client;

    public SyncReportTests(SyncReportFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task A_finished_backup_pass_sends_a_sync_report_email()
    {
        var devices = _factory.GetService<IAndroidDeviceService>();
        var enrollment = await devices.CreateAsync("ReportPhone", "Test device", retentionDaysOverride: null);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/sync/report")
        {
            Content = JsonContent.Create(new { scanned = 10, uploaded = 3, duplicated = 7, failed = 0 })
        };
        request.Headers.Add(DeviceTokenHeader, enrollment.Token);

        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("sent", await response.Content.ReadAsStringAsync());

        var mail = Assert.Single(_factory.Emails.Sent, m => m.Subject.Contains("ReportPhone"));
        Assert.Contains("sync report", mail.Subject);
        Assert.Contains("3 new", mail.Subject);
        Assert.Contains("ReportPhone", mail.TextBody);
        Assert.Contains("Scanned: 10", mail.TextBody);
        Assert.Contains("New files: 3", mail.TextBody);
        Assert.Contains("Already archived: 7", mail.TextBody);
    }

    [Fact]
    public async Task A_report_without_a_token_is_rejected()
    {
        var response = await _client.PostAsJsonAsync(
            "/api/sync/report",
            new { scanned = 1, uploaded = 0, duplicated = 0, failed = 0 });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_manual_staging_run_sends_a_sync_report_email()
    {
        var source = CreateSourceFolder("ManualStagingReport", withPhoto: true);

        try
        {
            var mappingId = await CreateMappingAsync("ManualStagingReport", source);

            var runner = _factory.GetService<IStagingIngestRunner>();
            var summary = await runner.RunMappingAsync(mappingId, alwaysNotify: true);

            Assert.Equal(1, summary.Stored);

            var mail = Assert.Single(_factory.Emails.Sent, m => m.Subject.Contains("ManualStagingReport"));
            Assert.Contains("sync report", mail.Subject);
            Assert.Contains("1 new", mail.Subject);
            Assert.Contains("Scanned: 1", mail.TextBody);
            Assert.Contains("New files: 1", mail.TextBody);
        }
        finally
        {
            Directory.Delete(source, recursive: true);
        }
    }

    [Fact]
    public async Task An_automatic_staging_pass_without_new_files_sends_nothing()
    {
        var source = CreateSourceFolder("QuietStagingReport", withPhoto: false);

        try
        {
            var mappingId = await CreateMappingAsync("QuietStagingReport", source);

            var runner = _factory.GetService<IStagingIngestRunner>();
            var summary = await runner.RunMappingAsync(mappingId);

            Assert.Equal(0, summary.Stored);
            Assert.DoesNotContain(_factory.Emails.Sent, m => m.Subject.Contains("QuietStagingReport"));
        }
        finally
        {
            Directory.Delete(source, recursive: true);
        }
    }

    private static string CreateSourceFolder(string label, bool withPhoto)
    {
        var source = Path.Combine(Path.GetTempPath(), $"fps-{label}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(source);

        if (withPhoto)
        {
            var path = Path.Combine(source, "IMG_staging_report.png");
            File.WriteAllBytes(path, Convert.FromBase64String(OnePixelPng));
            // Older than StagingIngest:FileSettleDelaySeconds so the file is not deferred.
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-10));
        }

        return source;
    }

    private async Task<int> CreateMappingAsync(string name, string source)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();

        var mapping = new StagingMapping
        {
            Name = name,
            SourceLocalPath = source,
            TargetNasRoot = _factory.ArchiveRoot!,
            TargetDeviceLabel = "StagingReport",
            IncludeSubdirectories = true,
            PostIngestAction = PostIngestAction.KeepSource,
            // Disabled so the background polling worker never races the manual run under test.
            IsEnabled = false,
            CreatedUtc = DateTime.UtcNow
        };

        db.StagingMappings.Add(mapping);
        await db.SaveChangesAsync();
        return mapping.Id;
    }
}

