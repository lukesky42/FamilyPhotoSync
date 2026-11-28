using FamilyPhotoSync.Core.Smb;
using Microsoft.Extensions.Logging;

namespace FamilyPhotoSync.Core.Services;

public sealed record NasStatusSnapshot(
    bool Connected,
    DateTime CheckedAtUtc,
    string? Error,
    string ShareRoot,
    bool Reauthenticated = false);

/// <summary>Last known NAS health, shared between the workers and the Web Admin UI.</summary>
public sealed class NasStatusState
{
    private NasStatusSnapshot _current = new(false, DateTime.MinValue, "The NAS connection has not been checked yet.", string.Empty);

    public NasStatusSnapshot Current => Volatile.Read(ref _current);

    public void Update(NasStatusSnapshot snapshot) => Volatile.Write(ref _current, snapshot);
}

public interface INasMonitorService
{
    /// <summary>Ensures the SMB session is alive and records the result.</summary>
    Task<NasStatusSnapshot> CheckAsync(CancellationToken cancellationToken = default);
}

public sealed class NasMonitorService(
    INasSettingsProvider nasSettings,
    ISmbSessionManager smbSession,
    NasStatusState state,
    IActivityLog activityLog,
    TimeProvider timeProvider,
    ILogger<NasMonitorService> logger) : INasMonitorService
{
    public async Task<NasStatusSnapshot> CheckAsync(CancellationToken cancellationToken = default)
    {
        var settings = await nasSettings.GetConnectionSettingsAsync(cancellationToken).ConfigureAwait(false);
        var previous = state.Current;

        NasStatusSnapshot snapshot;
        if (!settings.IsConfigured)
        {
            snapshot = new NasStatusSnapshot(
                false,
                timeProvider.GetUtcNow().UtcDateTime,
                "The NAS share is not configured. Set host and share name in Settings.",
                string.Empty);
        }
        else
        {
            var result = await smbSession.EnsureConnectedAsync(settings, cancellationToken).ConfigureAwait(false);
            snapshot = new NasStatusSnapshot(
                result.Connected,
                timeProvider.GetUtcNow().UtcDateTime,
                result.Error,
                settings.ShareRoot,
                result.Reauthenticated);
        }

        state.Update(snapshot);

        if (previous.Connected != snapshot.Connected)
        {
            if (snapshot.Connected)
            {
                await activityLog.InfoAsync(ActivityCategories.Nas, $"NAS share {snapshot.ShareRoot} is reachable.", cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await activityLog.WarnAsync(ActivityCategories.Nas, "NAS share is unreachable.", snapshot.Error, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        else if (!snapshot.Connected && previous.Error != snapshot.Error)
        {
            logger.LogDebug("NAS health check still failing: {Error}", snapshot.Error);
        }

        return snapshot;
    }
}
