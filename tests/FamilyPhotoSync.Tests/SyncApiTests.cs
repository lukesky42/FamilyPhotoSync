using System.Net;
using System.Net.Http.Json;
using FamilyPhotoSync.Core.Services;
using FamilyPhotoSync.Core.Smb;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace FamilyPhotoSync.Tests;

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
    private readonly string? _archiveRoot;

    public FamilyPhotoSyncAppFactory()
        : this(requireAdminAuth: false, useLocalArchive: false)
    {
    }

    protected FamilyPhotoSyncAppFactory(bool requireAdminAuth, bool useLocalArchive)
    {
        _requireAdminAuth = requireAdminAuth;
        _archiveRoot = useLocalArchive ? Path.Combine(_root, "archive") : null;

        if (_archiveRoot is not null)
        {
            Directory.CreateDirectory(_archiveRoot);
            Smb.Connected = true;
        }
    }

    public FakeSmbSessionManager Smb { get; } = new();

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

            configuration.AddInMemoryCollection(settings);
        });

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<ISmbSessionManager>();
            services.AddSingleton<ISmbSessionManager>(Smb);
        });
    }

    public T GetService<T>() where T : notnull => Services.GetRequiredService<T>();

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

    private sealed record HeartbeatPayload(string DeviceName, bool Enabled, int RetentionDays);

    private sealed record VerifyPayload(bool Exists);
}

