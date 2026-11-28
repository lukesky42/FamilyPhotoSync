package net.familyphotosync.app.work

import android.content.Context
import androidx.work.Constraints
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.ExistingWorkPolicy
import androidx.work.NetworkType
import androidx.work.OneTimeWorkRequestBuilder
import androidx.work.PeriodicWorkRequestBuilder
import androidx.work.WorkManager
import net.familyphotosync.app.data.SyncPreferences
import java.time.Duration
import java.time.LocalDateTime
import java.time.LocalTime
import java.util.concurrent.TimeUnit

/**
 * Schedules the daily backup (spec Â§2.2): a unique periodic request aligned to the configured
 * `PreferredSyncHour`, restricted to unmetered (Wi-Fi) networks.
 */
object SyncScheduler {

    private const val UNIQUE_PERIODIC = "family-photo-sync-periodic"
    private const val UNIQUE_NOW = "family-photo-sync-now"

    fun schedule(context: Context, preferredSyncHour: Int = SyncPreferences(context).config?.preferredSyncHour ?: 2) {
        val constraints = Constraints.Builder()
            .setRequiredNetworkType(NetworkType.UNMETERED)
            .setRequiresBatteryNotLow(true)
            .build()

        val request = PeriodicWorkRequestBuilder<SyncWorker>(24, TimeUnit.HOURS)
            .setConstraints(constraints)
            .setInitialDelay(initialDelayMillis(preferredSyncHour), TimeUnit.MILLISECONDS)
            .addTag(TAG)
            .build()

        WorkManager.getInstance(context).enqueueUniquePeriodicWork(
            UNIQUE_PERIODIC,
            ExistingPeriodicWorkPolicy.UPDATE,
            request,
        )
    }

    /** Queues an immediate pass (manual "Back up now"); works on metered networks too. */
    fun runNow(context: Context, unmeteredOnly: Boolean = false) {
        val constraints = Constraints.Builder()
            .setRequiredNetworkType(if (unmeteredOnly) NetworkType.UNMETERED else NetworkType.CONNECTED)
            .build()

        val request = OneTimeWorkRequestBuilder<SyncWorker>()
            .setConstraints(constraints)
            .addTag(TAG)
            .build()

        WorkManager.getInstance(context).enqueueUniqueWork(UNIQUE_NOW, ExistingWorkPolicy.KEEP, request)
    }

    fun cancelNow(context: Context) =
        WorkManager.getInstance(context).cancelUniqueWork(UNIQUE_NOW)

    fun initialDelayMillis(preferredSyncHour: Int): Long {
        val now = LocalDateTime.now()
        var next = now.toLocalDate().atTime(LocalTime.of(preferredSyncHour.coerceIn(0, 23), 0))
        if (!next.isAfter(now)) next = next.plusDays(1)
        return Duration.between(now, next).toMillis()
    }

    const val TAG = "family-photo-sync"
}

