using FamilyPhotoSync.Core.Data;
using FamilyPhotoSync.Core.Services;
using FamilyPhotoSync.Core.Smb;
using FamilyPhotoSync.Core.Storage;

namespace FamilyPhotoSync.Tests;

internal sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
{
    private DateTimeOffset _now = now;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan duration) => _now += duration;
}

internal sealed class FixedDateResolver : IMediaDateResolver
{
    public CaptureDateResult Resolve(string filePath, DateTime? fallbackLocalDate) =>
        new(new DateTime(2025, 1, 15), CaptureDateSource.ClientProvided);
}

internal sealed class StubSmbSessionManager : ISmbSessionManager
{
    public bool SupportsCredentialBinding => false;

    public Task<SmbConnectionResult> EnsureConnectedAsync(SmbConnectionSettings settings, CancellationToken cancellationToken = default) =>
        Task.FromResult(SmbConnectionResult.Ok());

    public Task<SmbConnectionResult> VerifyWriteAccessAsync(SmbConnectionSettings settings, CancellationToken cancellationToken = default) =>
        Task.FromResult(SmbConnectionResult.Ok());

    public Task DisconnectAsync(SmbConnectionSettings settings, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}

internal sealed class StubNasSettingsProvider : INasSettingsProvider
{
    public Task<SmbConnectionSettings> GetConnectionSettingsAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<NasSettingsView> GetViewAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task SaveAsync(NasSettingsUpdate update, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task InitializeAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}

internal sealed class StubNotificationService : ISyncNotificationService
{
    public Task<bool> NotifyAsync(SyncReport report, CancellationToken cancellationToken = default) =>
        Task.FromResult(false);
}
