using FamilyPhotoSync.Core.Storage;
using Microsoft.Extensions.Logging;

namespace FamilyPhotoSync.Core.Smb;

/// <summary>
/// Fallback for non-Windows hosts (Linux systemd, macOS). The share is expected to be
/// mounted by the OS; this implementation only verifies that the UNC target is writable.
/// </summary>
public sealed class MountedShareSmbSessionManager(ILogger<MountedShareSmbSessionManager> logger) : ISmbSessionManager
{
    public bool SupportsCredentialBinding => false;

    public Task<SmbConnectionResult> EnsureConnectedAsync(SmbConnectionSettings settings, CancellationToken cancellationToken = default) =>
        VerifyWriteAccessAsync(settings, cancellationToken);

    public async Task<SmbConnectionResult> VerifyWriteAccessAsync(SmbConnectionSettings settings, CancellationToken cancellationToken = default)
    {
        if (!settings.IsConfigured)
        {
            return SmbConnectionResult.Fail("The NAS share is not configured (Host/ShareName missing).");
        }

        var rootError = NasPath.GetValidationError(settings.ShareRoot);
        if (rootError is not null)
        {
            return SmbConnectionResult.Fail(rootError);
        }

        var probePath = Path.Combine(settings.ShareRoot, $".fps-write-probe-{Guid.NewGuid():N}.tmp");

        try
        {
            await using (var probe = new FileStream(probePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16, FileOptions.Asynchronous))
            {
                await probe.WriteAsync("probe"u8.ToArray(), cancellationToken).ConfigureAwait(false);
            }

            return SmbConnectionResult.Ok();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("NAS share {ShareRoot} is not writable: {Error}", settings.ShareRoot, ex.Message);
            return SmbConnectionResult.Fail(
                $"The share {settings.ShareRoot} is not writable. Mount the SMB share for the service account ({ex.Message}).");
        }
        finally
        {
            try
            {
                if (File.Exists(probePath))
                {
                    File.Delete(probePath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Harmless leftover probe file.
            }
        }
    }

    public Task DisconnectAsync(SmbConnectionSettings settings, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}
