using FamilyPhotoSync.Core;
using FamilyPhotoSync.Core.Data;
using FamilyPhotoSync.Core.Options;
using FamilyPhotoSync.Core.Services;
using FamilyPhotoSync.Server.Api;
using FamilyPhotoSync.Server.Infrastructure;
using FamilyPhotoSync.Server.Workers;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseWindowsService(options => options.ServiceName = "FamilyPhotoSync");

builder.Services.AddSingleton(AppPaths.Resolve);
builder.Services.AddSingleton<IArchiveBrowser, ArchiveBrowser>();
builder.Services.AddSingleton<IThumbnailService, ThumbnailService>();

builder.Services.AddRazorPages(options =>
{
    // Public pages: the login form itself, the error page and the read-only gallery.
    options.Conventions.AllowAnonymousToPage("/Login");
    options.Conventions.AllowAnonymousToPage("/Error");
    options.Conventions.AllowAnonymousToFolder("/Gallery");
});

builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/Login";
        options.LogoutPath = "/Login";
        options.AccessDeniedPath = "/Login";
        options.Cookie.Name = "FamilyPhotoSync.Admin";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.ExpireTimeSpan = TimeSpan.FromDays(7);
        options.SlidingExpiration = true;
    });

// Everything gets the requirement, but it only fails when AdminAuth is configured and the
// caller is anonymous. Resolved at request time so configuration/test overrides are honoured.
builder.Services.AddSingleton<IAuthorizationHandler, AdminAuthHandler>();
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .AddRequirements(new AdminAuthRequirement())
        .Build();
});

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

app.UseAuthentication();
app.UseAuthorization();

app.MapRazorPages();
app.MapSyncApi();
app.MapGalleryApi();
app.MapGet("/healthz", (NasStatusState state) =>
{
    var snapshot = state.Current;
    return snapshot.Connected
        ? Results.Ok(new { status = "ok", nas = snapshot.ShareRoot, checkedAtUtc = snapshot.CheckedAtUtc })
        : Results.Json(
            new { status = "degraded", nas = snapshot.ShareRoot, error = snapshot.Error, checkedAtUtc = snapshot.CheckedAtUtc },
            statusCode: StatusCodes.Status503ServiceUnavailable);
})
.AllowAnonymous();

var resolvedAdminAuth = app.Services.GetRequiredService<IOptions<AdminAuthOptions>>().Value;
if (resolvedAdminAuth.IsConfigured)
{
    if (resolvedAdminAuth.UsesDefaultPassword)
    {
        app.Logger.LogWarning(
            "AdminAuth:Password is still the default value. Change it in appsettings.json — the Web Admin UI is protected by a well-known password.");
    }
    else
    {
        app.Logger.LogInformation("Web Admin UI protected by AdminAuth user {User}.", resolvedAdminAuth.Username);
    }
}
else
{
    app.Logger.LogWarning(
        "AdminAuth is not configured: the Web Admin UI is open to anyone who can reach this port. Set AdminAuth:Username and AdminAuth:Password.");
}

app.Run();

/// <summary>Exposed so integration tests can host the real application.</summary>
public partial class Program;
