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

    public static IEndpointRouteBuilder MapSyncApi(this IEndpointRouteBuilder app)
    {
        // Phones authenticate with their own device token, not with the admin cookie.
        var group = app.MapGroup("/api/sync").AllowAnonymous();

        group.MapPost("/upload", UploadAsync);
        group.MapGet("/verify", VerifyAsync);
        group.MapGet("/policy", PolicyAsync);
        group.MapPost("/heartbeat", HeartbeatAsync);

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
                TargetNasRoot = nas.ShareRoot,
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

        return Results.Ok(new
        {
            deviceName = device.Name,
            retentionDays = device.RetentionDaysOverride ?? policyValue.RetentionDays,
            maxUploadBytes = policyValue.MaxUploadBytes,
            requireSha256 = policyValue.RequireSha256Header,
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
