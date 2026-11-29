using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FamilyPhotoSync.Core.Data;
using FamilyPhotoSync.Core.Options;
using FamilyPhotoSync.Core.Security;
using FamilyPhotoSync.Core.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FamilyPhotoSync.Core.Services;

public sealed record DeviceEnrollment(int DeviceId, string Name, string Token);

/// <summary>Values edited on the Devices page (create + edit share the same shape).</summary>
public sealed record DeviceUpsert(
    string Name,
    string PlatformLabel,
    string? TargetSubfolder,
    int? RetentionDaysOverride,
    bool IsEnabled,
    bool ScheduleEnabled,
    ScheduleFrequency ScheduleFrequency,
    int ScheduleHour,
    int ScheduleMinute,
    int ScheduleDayOfWeek,
    string? TargetNasRoot = null);

public interface IAndroidDeviceService
{
    Task<IReadOnlyList<AndroidDevice>> ListAsync(CancellationToken cancellationToken = default);

    Task<DeviceEnrollment> CreateAsync(string name, string platformLabel, int? retentionDaysOverride, CancellationToken cancellationToken = default);

    /// <summary>Creates a device with an explicit target folder and schedule.</summary>
    Task<DeviceEnrollment> CreateAsync(DeviceUpsert request, CancellationToken cancellationToken = default);

    Task<bool> UpdateAsync(int deviceId, DeviceUpsert request, CancellationToken cancellationToken = default);

    Task<AndroidDevice?> GetAsync(int deviceId, CancellationToken cancellationToken = default);

    /// <summary>Returns the device matching the presented client token, or <c>null</c>.</summary>
    Task<AndroidDevice?> AuthenticateAsync(string? token, CancellationToken cancellationToken = default);

    /// <summary>Recoverable token for QR onboarding (encrypted at rest).</summary>
    Task<string?> GetTokenAsync(int deviceId, CancellationToken cancellationToken = default);

    Task<string?> RotateTokenAsync(int deviceId, CancellationToken cancellationToken = default);

    Task<bool> SetEnabledAsync(int deviceId, bool enabled, CancellationToken cancellationToken = default);

    /// <summary>
    /// Changes the device's full NAS target root (blank = use the global share). Returns the updated
    /// device, or <c>null</c> when it does not exist; throws <see cref="ArgumentException"/> when the
    /// path is not an allowed absolute target.
    /// </summary>
    Task<AndroidDevice?> UpdateTargetNasRootAsync(int deviceId, string? targetNasRoot, CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(int deviceId, CancellationToken cancellationToken = default);

    Task TouchAsync(int deviceId, bool afterUpload, CancellationToken cancellationToken = default);

    string BuildQrPayload(AndroidDevice device, string token, string serverUrl);
}

public sealed class AndroidDeviceService(
    IServiceScopeFactory scopeFactory,
    ISecretProtector protector,
    IOptionsMonitor<AssetStorageOptions> storageOptions,
    TimeProvider timeProvider,
    ILogger<AndroidDeviceService> logger) : IAndroidDeviceService
{
    public async Task<IReadOnlyList<AndroidDevice>> ListAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();

        return await db.AndroidDevices
            .AsNoTracking()
            .OrderBy(d => d.Name)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<DeviceEnrollment> CreateAsync(
        string name,
        string platformLabel,
        int? retentionDaysOverride,
        CancellationToken cancellationToken = default) =>
        await CreateAsync(
            new DeviceUpsert(
                name,
                platformLabel,
                TargetSubfolder: null,
                retentionDaysOverride,
                IsEnabled: true,
                ScheduleEnabled: false,
                ScheduleFrequency.Daily,
                ScheduleHour: 2,
                ScheduleMinute: 0,
                ScheduleDayOfWeek: (int)DayOfWeek.Sunday),
            cancellationToken).ConfigureAwait(false);

    public async Task<DeviceEnrollment> CreateAsync(DeviceUpsert request, CancellationToken cancellationToken = default)
    {
        var values = Validate(request);

        var token = GenerateToken();

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();

        if (await db.AndroidDevices.AnyAsync(d => d.Name == values.Name, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException($"A device named '{values.Name}' already exists.");
        }

        var device = new AndroidDevice
        {
            Name = values.Name,
            PlatformLabel = values.PlatformLabel,
            TargetSubfolder = values.TargetSubfolder,
            TargetNasRoot = values.TargetNasRoot,
            ProtectedToken = protector.Protect(token),
            IsEnabled = values.IsEnabled,
            RetentionDaysOverride = values.RetentionDaysOverride,
            ScheduleEnabled = values.ScheduleEnabled,
            ScheduleFrequency = values.ScheduleFrequency,
            ScheduleHour = values.ScheduleHour,
            ScheduleMinute = values.ScheduleMinute,
            ScheduleDayOfWeek = values.ScheduleDayOfWeek,
            CreatedUtc = timeProvider.GetUtcNow().UtcDateTime
        };

        db.AndroidDevices.Add(device);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        logger.LogInformation("Enrolled Android device {Device} (id {DeviceId}).", values.Name, device.Id);

        return new DeviceEnrollment(device.Id, device.Name, token);
    }

    public async Task<bool> UpdateAsync(int deviceId, DeviceUpsert request, CancellationToken cancellationToken = default)
    {
        var values = Validate(request);

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();

        var device = await db.AndroidDevices.FirstOrDefaultAsync(d => d.Id == deviceId, cancellationToken)
            .ConfigureAwait(false);

        if (device is null)
        {
            return false;
        }

        if (await db.AndroidDevices.AnyAsync(d => d.Name == values.Name && d.Id != deviceId, cancellationToken)
                .ConfigureAwait(false))
        {
            throw new InvalidOperationException($"A device named '{values.Name}' already exists.");
        }

        device.Name = values.Name;
        device.PlatformLabel = values.PlatformLabel;
        device.TargetSubfolder = values.TargetSubfolder;
        device.TargetNasRoot = values.TargetNasRoot;
        device.RetentionDaysOverride = values.RetentionDaysOverride;
        device.IsEnabled = values.IsEnabled;
        device.ScheduleEnabled = values.ScheduleEnabled;
        device.ScheduleFrequency = values.ScheduleFrequency;
        device.ScheduleHour = values.ScheduleHour;
        device.ScheduleMinute = values.ScheduleMinute;
        device.ScheduleDayOfWeek = values.ScheduleDayOfWeek;

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    private DeviceUpsert Validate(DeviceUpsert request)
    {
        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            throw new ArgumentException("The device name is required.", nameof(request));
        }

        // Blank means "use the device name"; a single slash means the archive root.
        string? subfolder;
        if (string.IsNullOrWhiteSpace(request.TargetSubfolder))
        {
            subfolder = name;
        }
        else if (request.TargetSubfolder.Trim().Trim('/').Length == 0)
        {
            subfolder = string.Empty;
        }
        else
        {
            subfolder = ArchivePathBuilder.NormalizeSubfolder(request.TargetSubfolder)
                ?? throw new ArgumentException(
                    "The target folder is invalid (absolute path, traversal or too deep).",
                    nameof(request));
        }

        return request with
        {
            Name = name,
            PlatformLabel = request.PlatformLabel?.Trim() ?? string.Empty,
            TargetSubfolder = subfolder,
            TargetNasRoot = NormalizeTargetNasRoot(request.TargetNasRoot),
            ScheduleHour = Math.Clamp(request.ScheduleHour, 0, 23),
            ScheduleMinute = Math.Clamp(request.ScheduleMinute, 0, 59),
            ScheduleDayOfWeek = Math.Clamp(request.ScheduleDayOfWeek, 0, 6),
            RetentionDaysOverride = request.RetentionDaysOverride is { } days ? Math.Max(0, days) : null
        };
    }

    /// <summary>
    /// Blank/null means "use the global NAS share"; otherwise an absolute UNC path (or a fully
    /// qualified local path when <c>AssetStorage:AllowNonUncTargets</c> is set).
    /// </summary>
    private string? NormalizeTargetNasRoot(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = Path.TrimEndingDirectorySeparator(raw.Trim());
        var error = NasPath.GetValidationError(trimmed, storageOptions.CurrentValue.AllowNonUncTargets);
        if (error is not null)
        {
            throw new ArgumentException($"The NAS target path is invalid: {error}", nameof(raw));
        }

        return trimmed;
    }

    public async Task<AndroidDevice?> GetAsync(int deviceId, CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();

        return await db.AndroidDevices
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == deviceId, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<AndroidDevice?> AuthenticateAsync(string? token, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        var presented = Encoding.UTF8.GetBytes(token.Trim());

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();

        var devices = await db.AndroidDevices
            .AsNoTracking()
            .Where(d => d.IsEnabled)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        foreach (var device in devices)
        {
            if (!protector.TryUnprotect(device.ProtectedToken, out var expected))
            {
                continue;
            }

            var expectedBytes = Encoding.UTF8.GetBytes(expected);
            if (expectedBytes.Length == presented.Length &&
                CryptographicOperations.FixedTimeEquals(expectedBytes, presented))
            {
                return device;
            }
        }

        return null;
    }

    public async Task<string?> GetTokenAsync(int deviceId, CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();
        var device = await db.AndroidDevices
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == deviceId, cancellationToken)
            .ConfigureAwait(false);

        if (device is null)
        {
            return null;
        }

        return protector.TryUnprotect(device.ProtectedToken, out var token) ? token : null;
    }

    public async Task<string?> RotateTokenAsync(int deviceId, CancellationToken cancellationToken = default)
    {
        var token = GenerateToken();

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();
        var device = await db.AndroidDevices.FirstOrDefaultAsync(d => d.Id == deviceId, cancellationToken).ConfigureAwait(false);
        if (device is null)
        {
            return null;
        }

        device.ProtectedToken = protector.Protect(token);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return token;
    }

    public async Task<bool> SetEnabledAsync(int deviceId, bool enabled, CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();
        var device = await db.AndroidDevices.FirstOrDefaultAsync(d => d.Id == deviceId, cancellationToken).ConfigureAwait(false);
        if (device is null)
        {
            return false;
        }

        device.IsEnabled = enabled;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<AndroidDevice?> UpdateTargetNasRootAsync(
        int deviceId,
        string? targetNasRoot,
        CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeTargetNasRoot(targetNasRoot);

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();
        var device = await db.AndroidDevices.FirstOrDefaultAsync(d => d.Id == deviceId, cancellationToken).ConfigureAwait(false);
        if (device is null)
        {
            return null;
        }

        device.TargetNasRoot = normalized;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        logger.LogInformation(
            "Device {Device} target NAS root set to {TargetRoot}.",
            device.Name,
            normalized ?? "(server default)");

        return device;
    }

    public async Task<bool> DeleteAsync(int deviceId, CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();
        var device = await db.AndroidDevices.FirstOrDefaultAsync(d => d.Id == deviceId, cancellationToken).ConfigureAwait(false);
        if (device is null)
        {
            return false;
        }

        db.AndroidDevices.Remove(device);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task TouchAsync(int deviceId, bool afterUpload, CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();
        var device = await db.AndroidDevices.FirstOrDefaultAsync(d => d.Id == deviceId, cancellationToken).ConfigureAwait(false);
        if (device is null)
        {
            return;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        device.LastSeenUtc = now;
        if (afterUpload)
        {
            device.LastUploadUtc = now;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public string BuildQrPayload(AndroidDevice device, string token, string serverUrl)
    {
        var payload = new
        {
            v = 1,
            name = device.Name,
            url = serverUrl.TrimEnd('/'),
            token,
            retentionDays = device.RetentionDaysOverride,
            targetNasRoot = device.TargetNasRoot,
            targetSubfolder = device.TargetSubfolder ?? device.Name
        };

        return JsonSerializer.Serialize(payload);
    }

    private static string GenerateToken() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
}
