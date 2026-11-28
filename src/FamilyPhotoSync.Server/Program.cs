using FamilyPhotoSync.Core;
using FamilyPhotoSync.Core.Data;
using FamilyPhotoSync.Core.Options;
using FamilyPhotoSync.Core.Services;
using FamilyPhotoSync.Server.Api;
using FamilyPhotoSync.Server.Infrastructure;
using FamilyPhotoSync.Server.Workers;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseWindowsService(options => options.ServiceName = "FamilyPhotoSync");

builder.Services.AddSingleton(AppPaths.Resolve);
builder.Services.AddRazorPages();
builder.Services.AddFamilyPhotoSyncCore(builder.Configuration);

builder.Services.AddDbContext<FamilyPhotoSyncDbContext>((services, options) =>
{
    var paths = services.GetRequiredService<AppPaths>();
    Directory.CreateDirectory(paths.DataDirectory);
    options.UseSqlite($"Data Source={Path.Combine(paths.DataDirectory, "FamilyPhotoSync.db")}");
});

builder.Services.AddDataProtection().SetApplicationName("FamilyPhotoSync");

if (OperatingSystem.IsWindows())
{
    // Encrypt the key ring itself; without this the keys protecting the SMB/SMTP secrets
    // would sit in plain text on the local disk (spec §2.1).
    var keyScope = builder.Configuration
        .GetSection(ServerOptions.SectionName)
        .Get<ServerOptions>()?
        .DataProtectionKeyScope;

    var protectToLocalMachine = string.Equals(keyScope, "LocalMachine", StringComparison.OrdinalIgnoreCase);
    builder.Services.AddDataProtection().ProtectKeysWithDpapi(protectToLocalMachine);
}

builder.Services.AddOptions<KeyManagementOptions>().Configure<AppPaths, ILoggerFactory>((options, paths, loggerFactory) =>
{
    Directory.CreateDirectory(paths.KeyDirectory);
    options.XmlRepository = new FileSystemXmlRepository(new DirectoryInfo(paths.KeyDirectory), loggerFactory);
});

builder.Services.AddHostedService<StagingIngestWorker>();
builder.Services.AddHostedService<NasHealthCheckWorker>();
builder.Services.AddHostedService<DailyDigestWorker>();

builder.WebHost.ConfigureKestrel((context, options) =>
{
    var policy = context.Configuration
        .GetSection(AndroidClientPolicyOptions.SectionName)
        .Get<AndroidClientPolicyOptions>();

    options.Limits.MaxRequestBodySize = policy?.MaxUploadBytes ?? 8L * 1024 * 1024 * 1024;
});

var app = builder.Build();

await DatabaseBootstrapper.InitializeAsync(app.Services);

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
}

app.UseStaticFiles();
app.UseRouting();
app.MapRazorPages();
app.MapSyncApi();
app.MapGet("/healthz", (NasStatusState state) =>
{
    var snapshot = state.Current;
    return snapshot.Connected
        ? Results.Ok(new { status = "ok", nas = snapshot.ShareRoot, checkedAtUtc = snapshot.CheckedAtUtc })
        : Results.Json(
            new { status = "degraded", nas = snapshot.ShareRoot, error = snapshot.Error, checkedAtUtc = snapshot.CheckedAtUtc },
            statusCode: StatusCodes.Status503ServiceUnavailable);
});

app.Run();

/// <summary>Exposed so integration tests can host the real application.</summary>
public partial class Program;
