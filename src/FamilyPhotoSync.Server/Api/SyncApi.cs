using System.Globalization;
using FamilyPhotoSync.Core.Data;
using FamilyPhotoSync.Core.Options;
using FamilyPhotoSync.Core.Services;
using FamilyPhotoSync.Core.Storage;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FamilyPhotoSync.Server.Api;

/// <summary>
/// Endpoints consumed by the Android clients (spec §1, §3.3). Uploads are streamed straight
/// into the atomic staging writer; nothing is buffered in memory.
/// </summary>
public static class SyncApi
{
    public const string DeviceTokenHeader = "X-Device-Token";
    private static readonly TimeSpan NasStatusFreshness = TimeSpan.FromMinutes(2);

    /// <summary>Body of <c>POST /api/sync/report</c> — the counters of one finished backup pass.</summary>
    public sealed record SyncReportRequest(int Scanned, int Uploaded, int Duplicated, int Failed, string? Message = null);

    /// <summary>Body of <c>POST /api/sync/settings</c>; blank/null resets to the server's NAS share.</summary>
    public sealed record SyncSettingsRequest(string? TargetNasRoot = null);

    public static IEndpointRouteBuilder MapSyncApi(this IEndpointRouteBuilder app)
    {
        // Phones authenticate with their own device token, not with the admin cookie.
        var group = app.MapGroup("/api/sync").AllowAnonymous();

        group.MapPost("/upload", UploadAsync);
        group.MapGet("/verify", VerifyAsync);
        group.MapGet("/policy", PolicyAsync);
        group.MapPost("/heartbeat", HeartbeatAsync);
        group.MapPost("/report", ReportAsync);
        group.MapPost("/settings", UpdateSettingsAsync);

        return app;
    }

    private static async Task<IResult> UploadAsync(
        HttpContext context,
        IAndroidDeviceService devices,
        IAssetStorageService storage,
        INasSettingsProvider nasSettings,
        INasMonitorService nasMonitor,
        NasStatusState nasState,
        IOptionsMonitor<AndroidClientPolicyOptions> policy,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var device = await devices.AuthenticateAsync(context.Request.Headers[DeviceTokenHeader], cancellationToken);
        if (device is null)
        {
            return Results.Problem("Unknown or disabled device token.", statusCode: StatusCodes.Status401Unauthorized);
        }

        var policyValue = policy.CurrentValue;
        var fileName = DecodeHeader(context.Request.Headers["X-File-Name"]);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return Results.Problem("The X-File-Name header is required.", statusCode: StatusCodes.Status400BadRequest);
        }

        var expectedSha = DecodeHeader(context.Request.Headers["X-Sha256"])?.Trim();
        if (policyValue.RequireSha256Header && string.IsNullOrWhiteSpace(expectedSha))
        {
            return Results.Problem("The X-Sha256 header is required.", statusCode: StatusCodes.Status400BadRequest);
        }

        if (context.Request.ContentLength is { } declaredLength && declaredLength > policyValue.MaxUploadBytes)
        {
            return Results.Problem("The upload exceeds the configured maximum size.", statusCode: StatusCodes.Status413PayloadTooLarge);
        }

        var nasStatus = nasState.Current;
        if (!nasStatus.Connected || timeProvider.GetUtcNow() - nasStatus.CheckedAtUtc > NasStatusFreshness)
        {
            nasStatus = await nasMonitor.CheckAsync(cancellationToken);
        }

        if (!nasStatus.Connected)
        {
            return Results.Json(
                new { status = "nasUnavailable", message = nasStatus.Error ?? "The NAS share is not reachable." },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var nas = await nasSettings.GetConnectionSettingsAsync(cancellationToken);
        var captureDate = ParseCapturedDate(context.Request.Headers["X-Captured-Utc"]);

        var result = await storage.IngestAsync(
            new IngestRequest
            {
                Content = context.Request.Body,
                SourceLabel = device.Name,
                TargetSubfolder = device.TargetSubfolder,
                // A device may point at its own archive root; blank follows the global NAS share.
                TargetNasRoot = string.IsNullOrWhiteSpace(device.TargetNasRoot) ? nas.ShareRoot : device.TargetNasRoot,
                FileName = fileName,
                ExpectedSha256 = expectedSha,
                CapturedDateFallback = captureDate,
                Origin = IngestOrigin.AndroidUpload,
                DeviceId = device.Id
            },
            cancellationToken);

        await devices.TouchAsync(device.Id, result.Status is IngestStatus.Stored or IngestStatus.Duplicate, cancellationToken);

        return result.Status switch
        {
            IngestStatus.Stored => Results.Json(ToPayload("stored", result), statusCode: StatusCodes.Status201Created),
            IngestStatus.Duplicate => Results.Ok(ToPayload("duplicate", result)),
            IngestStatus.HashMismatch => Results.Json(ToPayload("hashMismatch", result), statusCode: StatusCodes.Status422UnprocessableEntity),
            IngestStatus.InvalidRequest => Results.Json(ToPayload("invalidRequest", result), statusCode: StatusCodes.Status400BadRequest),
            _ => Results.Json(ToPayload("failed", result), statusCode: StatusCodes.Status500InternalServerError)
        };
    }

    private static async Task<IResult> VerifyAsync(
        HttpContext context,
        string? sha256,
        IAndroidDeviceService devices,
        FamilyPhotoSyncDbContext db,
        CancellationToken cancellationToken)
    {
        var device = await devices.AuthenticateAsync(context.Request.Headers[DeviceTokenHeader], cancellationToken);
        if (device is null)
        {
            return Results.Problem("Unknown or disabled device token.", statusCode: StatusCodes.Status401Unauthorized);
        }

        var hash = sha256?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(hash) || hash.Length != 64)
        {
            return Results.Problem("A 64 character SHA-256 value is required.", statusCode: StatusCodes.Status400BadRequest);
        }

        var match = await db.SyncedAssets
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.SourceLabel == device.Name && a.Sha256Hash == hash, cancellationToken);

        return Results.Ok(new
        {
            exists = match is not null,
            relativePath = match?.RelativePath,
            sizeBytes = match?.SizeBytes
        });
    }

    private static async Task<IResult> PolicyAsync(
        HttpContext context,
        IAndroidDeviceService devices,
        INasSettingsProvider nasSettings,
        IOptionsMonitor<AndroidClientPolicyOptions> policy,
        IOptionsMonitor<StagingIngestOptions> ingestOptions,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var device = await devices.AuthenticateAsync(context.Request.Headers[DeviceTokenHeader], cancellationToken);
        if (device is null)
        {
            return Results.Problem("Unknown or disabled device token.", statusCode: StatusCodes.Status401Unauthorized);
        }

        var policyValue = policy.CurrentValue;
        var nas = await nasSettings.GetConnectionSettingsAsync(cancellationToken);

        return Results.Ok(new
        {
            deviceName = device.Name,
            retentionDays = device.RetentionDaysOverride ?? policyValue.RetentionDays,
            maxUploadBytes = policyValue.MaxUploadBytes,
            requireSha256 = policyValue.RequireSha256Header,
            targetNasRoot = device.TargetNasRoot,
            targetNasRootEffective = string.IsNullOrWhiteSpace(device.TargetNasRoot) ? nas.ShareRoot : device.TargetNasRoot,
            targetSubfolder = device.TargetSubfolder ?? device.Name,
            allowedExtensions = ingestOptions.CurrentValue.AllowedExtensions,
            schedule = new
            {
                enabled = device.ScheduleEnabled,
                frequency = device.ScheduleFrequency.ToString(),
                hour = device.ScheduleHour,
                minute = device.ScheduleMinute,
                dayOfWeek = device.ScheduleDayOfWeek
            },
            serverTimeUtc = timeProvider.GetUtcNow()
        });
    }

    private static async Task<IResult> HeartbeatAsync(
        HttpContext context,
        IAndroidDeviceService devices,
        IOptionsMonitor<AndroidClientPolicyOptions> policy,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var device = await devices.AuthenticateAsync(context.Request.Headers[DeviceTokenHeader], cancellationToken);
        if (device is null)
        {
            return Results.Problem("Unknown or disabled device token.", statusCode: StatusCodes.Status401Unauthorized);
        }

        await devices.TouchAsync(device.Id, afterUpload: false, cancellationToken);

        return Results.Ok(new
        {
            deviceName = device.Name,
            enabled = device.IsEnabled,
            retentionDays = device.RetentionDaysOverride ?? policy.CurrentValue.RetentionDays,
            serverTimeUtc = timeProvider.GetUtcNow()
        });
    }

    /// <summary>
    /// Called by the phone after every backup pass (manual or scheduled). Sends the "sync report"
    /// email; the phone never fails a backup because mail delivery failed.
    /// </summary>
    private static async Task<IResult> ReportAsync(
        HttpContext context,
        SyncReportRequest request,
        IAndroidDeviceService devices,
        ISyncNotificationService notifications,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var device = await devices.AuthenticateAsync(context.Request.Headers[DeviceTokenHeader], cancellationToken);
        if (device is null)
        {
            return Results.Problem("Unknown or disabled device token.", statusCode: StatusCodes.Status401Unauthorized);
        }

        var report = new SyncReport(
            SyncReports.Backup,
            device.Name,
            Math.Max(0, request.Scanned),
            Math.Max(0, request.Uploaded),
            Math.Max(0, request.Duplicated),
            Math.Max(0, request.Failed),
            Truncate(request.Message, 500),
            timeProvider.GetUtcNow().UtcDateTime);

        var mailed = await notifications.NotifyAsync(report, cancellationToken);
        await devices.TouchAsync(device.Id, afterUpload: false, cancellationToken);

        return Results.Ok(new { status = mailed ? "sent" : "skipped" });
    }

    /// <summary>
    /// Lets the phone change its own full NAS target path (Settings → *NAS target path*). A blank
    /// value resets to the server's configured share.
    /// </summary>
    private static async Task<IResult> UpdateSettingsAsync(
        HttpContext context,
        SyncSettingsRequest request,
        IAndroidDeviceService devices,
        INasSettingsProvider nasSettings,
        IActivityLog activityLog,
        CancellationToken cancellationToken)
    {
        var device = await devices.AuthenticateAsync(context.Request.Headers[DeviceTokenHeader], cancellationToken);
        if (device is null)
        {
            return Results.Problem("Unknown or disabled device token.", statusCode: StatusCodes.Status401Unauthorized);
        }

        AndroidDevice? updated;
        try
        {
            updated = await devices.UpdateTargetNasRootAsync(device.Id, request.TargetNasRoot, cancellationToken);
        }
        catch (ArgumentException ex)
        {
            return Results.Problem(ex.Message, statusCode: StatusCodes.Status400BadRequest);
        }

        if (updated is null)
        {
            return Results.NotFound();
        }

        var nas = await nasSettings.GetConnectionSettingsAsync(cancellationToken);
        var effectiveRoot = string.IsNullOrWhiteSpace(updated.TargetNasRoot) ? nas.ShareRoot : updated.TargetNasRoot;

        await activityLog.InfoAsync(
            ActivityCategories.Android,
            $"Device '{updated.Name}' target NAS path set to '{effectiveRoot}'.",
            cancellationToken: cancellationToken);

        return Results.Ok(new
        {
            status = "updated",
            targetNasRoot = updated.TargetNasRoot,
            targetNasRootEffective = effectiveRoot,
            targetSubfolder = updated.TargetSubfolder ?? updated.Name
        });
    }

    private static string? Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    private static object ToPayload(string status, IngestResult result) => new
    {
        status,
        message = result.Message,
        sha256 = result.Sha256,
        sizeBytes = result.SizeBytes,
        relativePath = result.RelativePath,
        storedFileName = result.StoredFileName,
        capturedAtLocal = result.CapturedAtLocal,
        renamedForCollision = result.RenamedForCollision
    };

    /// <summary>HTTP headers are ASCII; clients percent-encode non-ASCII file names.</summary>
    private static string? DecodeHeader(string? headerValue)
    {
        if (string.IsNullOrWhiteSpace(headerValue))
        {
            return null;
        }

        var value = headerValue.Trim();

        try
        {
            return value.Contains('%') ? Uri.UnescapeDataString(value) : value;
        }
        catch (UriFormatException)
        {
            return value;
        }
    }

    private static DateTime? ParseCapturedDate(string? headerValue)
    {
        if (string.IsNullOrWhiteSpace(headerValue))
        {
            return null;
        }

        // The value is the wall-clock capture time of the phone; keep it as supplied so the
        // {YYYY}/{MM}/{DD} folders match the day the photo was taken.
        return DateTimeOffset.TryParse(headerValue, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? DateTime.SpecifyKind(parsed.DateTime, DateTimeKind.Unspecified)
            : null;
    }
}
