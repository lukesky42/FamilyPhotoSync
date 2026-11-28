using FamilyPhotoSync.Core.Options;
using FamilyPhotoSync.Core.Services;
using Microsoft.Extensions.Options;

namespace FamilyPhotoSync.Server.Workers;

/// <summary>
/// Re-validates the SMB session periodically so an idle timeout or NAS reboot is recovered
/// automatically before the next upload or staging pass (spec §3.1).
/// </summary>
public sealed class NasHealthCheckWorker(
    INasMonitorService nasMonitor,
    INasSettingsProvider nasSettings,
    IOptionsMonitor<NasSmbPolicyOptions> options,
    ILogger<NasHealthCheckWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken).ConfigureAwait(false);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var snapshot = await nasMonitor.CheckAsync(stoppingToken).ConfigureAwait(false);
                if (snapshot.Connected)
                {
                    logger.LogDebug("NAS health check succeeded for {ShareRoot}.", snapshot.ShareRoot);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "NAS health check failed unexpectedly.");
            }

            var view = await nasSettings.GetViewAsync(stoppingToken).ConfigureAwait(false);
            var minutes = view.HealthCheckIntervalMinutes > 0
                ? view.HealthCheckIntervalMinutes
                : Math.Max(1, options.CurrentValue.HealthCheckIntervalMinutes);

            try
            {
                await Task.Delay(TimeSpan.FromMinutes(minutes), stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
