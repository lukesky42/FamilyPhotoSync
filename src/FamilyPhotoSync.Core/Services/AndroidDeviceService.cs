using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FamilyPhotoSync.Core.Data;
using FamilyPhotoSync.Core.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FamilyPhotoSync.Core.Services;

public sealed record DeviceEnrollment(int DeviceId, string Name, string Token);

public interface IAndroidDeviceService
{
    Task<IReadOnlyList<AndroidDevice>> ListAsync(CancellationToken cancellationToken = default);

    Task<DeviceEnrollment> CreateAsync(string name, string platformLabel, int? retentionDaysOverride, CancellationToken cancellationToken = default);

    Task<AndroidDevice?> GetAsync(int deviceId, CancellationToken cancellationToken = default);

    /// <summary>Returns the device matching the presented client token, or <c>null</c>.</summary>
    Task<AndroidDevice?> AuthenticateAsync(string? token, CancellationToken cancellationToken = default);

    /// <summary>Recoverable token for QR onboarding (encrypted at rest).</summary>
    Task<string?> GetTokenAsync(int deviceId, CancellationToken cancellationToken = default);

    Task<string?> RotateTokenAsync(int deviceId, CancellationToken cancellationToken = default);

    Task<bool> SetEnabledAsync(int deviceId, bool enabled, CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(int deviceId, CancellationToken cancellationToken = default);

    Task TouchAsync(int deviceId, bool afterUpload, CancellationToken cancellationToken = default);

    string BuildQrPayload(AndroidDevice device, string token, string serverUrl);
}

public sealed class AndroidDeviceService(
    IServiceScopeFactory scopeFactory,
    ISecretProtector protector,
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
        CancellationToken cancellationToken = default)
    {
        var cleanName = name.Trim();
        if (cleanName.Length == 0)
        {
            throw new ArgumentException("The device name is required.", nameof(name));
        }

        var token = GenerateToken();

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();

        if (await db.AndroidDevices.AnyAsync(d => d.Name == cleanName, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException($"A device named '{cleanName}' already exists.");
        }

        var device = new AndroidDevice
        {
            Name = cleanName,
            PlatformLabel = platformLabel.Trim(),
            ProtectedToken = protector.Protect(token),
            IsEnabled = true,
            RetentionDaysOverride = retentionDaysOverride,
            CreatedUtc = timeProvider.GetUtcNow().UtcDateTime
        };

        db.AndroidDevices.Add(device);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        logger.LogInformation("Enrolled Android device {Device} (id {DeviceId}).", cleanName, device.Id);

        return new DeviceEnrollment(device.Id, device.Name, token);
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
            retentionDays = device.RetentionDaysOverride
        };

        return JsonSerializer.Serialize(payload);
    }

    private static string GenerateToken() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
}
