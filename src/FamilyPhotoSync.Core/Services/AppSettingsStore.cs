using FamilyPhotoSync.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FamilyPhotoSync.Core.Services;

/// <summary>Key/value access to the <c>AppSettings</c> table.</summary>
public interface IAppSettingsStore
{
    Task<string?> GetAsync(string key, CancellationToken cancellationToken = default);

    Task<Dictionary<string, string?>> GetManyAsync(IEnumerable<string> keys, CancellationToken cancellationToken = default);

    Task SetAsync(string key, string value, CancellationToken cancellationToken = default);

    Task SetManyAsync(IReadOnlyDictionary<string, string?> values, CancellationToken cancellationToken = default);
}

public sealed class AppSettingsStore(IServiceScopeFactory scopeFactory, TimeProvider timeProvider) : IAppSettingsStore
{
    public async Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();
        return await db.AppSettings
            .AsNoTracking()
            .Where(s => s.Key == key)
            .Select(s => s.Value)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<Dictionary<string, string?>> GetManyAsync(IEnumerable<string> keys, CancellationToken cancellationToken = default)
    {
        var keyList = keys.ToList();

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();
        var stored = await db.AppSettings
            .AsNoTracking()
            .Where(s => keyList.Contains(s.Key))
            .ToDictionaryAsync(s => s.Key, s => s.Value, cancellationToken)
            .ConfigureAwait(false);

        return keyList.ToDictionary(k => k, k => stored.TryGetValue(k, out var v) ? v : null);
    }

    public Task SetAsync(string key, string value, CancellationToken cancellationToken = default) =>
        SetManyAsync(new Dictionary<string, string?> { [key] = value }, cancellationToken);

    public async Task SetManyAsync(IReadOnlyDictionary<string, string?> values, CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FamilyPhotoSyncDbContext>();
        var now = timeProvider.GetUtcNow().UtcDateTime;

        foreach (var (key, value) in values)
        {
            var existing = await db.AppSettings.FirstOrDefaultAsync(s => s.Key == key, cancellationToken).ConfigureAwait(false);

            if (value is null)
            {
                if (existing is not null)
                {
                    db.AppSettings.Remove(existing);
                }

                continue;
            }

            if (existing is null)
            {
                db.AppSettings.Add(new AppSetting { Key = key, Value = value, UpdatedUtc = now });
            }
            else
            {
                existing.Value = value;
                existing.UpdatedUtc = now;
            }
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
