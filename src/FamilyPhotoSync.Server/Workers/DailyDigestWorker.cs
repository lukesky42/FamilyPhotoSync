using FamilyPhotoSync.Core.Options;
using FamilyPhotoSync.Core.Services;
using Microsoft.Extensions.Options;

namespace FamilyPhotoSync.Server.Workers;

/// <summary>Sends the daily backup digest email at the configured local hour (spec §1).</summary>
public sealed class DailyDigestWorker(
    IDigestService digestService,
    IOptionsMonitor<DigestOptions> options,
    TimeProvider timeProvider,
    ILogger<DailyDigestWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = TimeUntilNextRun(options.CurrentValue);

            try
            {
                await Task.Delay(delay, timeProvider, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (!options.CurrentValue.Enabled)
            {
                continue;
            }

            try
            {
                await digestService.SendDailyAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Daily digest could not be sent.");
                await Task.Delay(TimeSpan.FromMinutes(5), timeProvider, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    private TimeSpan TimeUntilNextRun(DigestOptions optionsValue)
    {
        var now = timeProvider.GetLocalNow();
        var hour = Math.Clamp(optionsValue.SendHourLocal, 0, 23);
        var next = new DateTimeOffset(now.Year, now.Month, now.Day, hour, 0, 0, now.Offset);

        if (next <= now)
        {
            next = next.AddDays(1);
        }

        return next - now;
    }
}
