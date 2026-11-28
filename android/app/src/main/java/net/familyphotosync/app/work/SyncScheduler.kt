package net.familyphotosync.app.work

import android.content.Context
import androidx.work.Constraints
import androidx.work.ExistingPeriodicWorkPolicy
import androidx.work.ExistingWorkPolicy
import androidx.work.NetworkType
import androidx.work.OneTimeWorkRequestBuilder
import androidx.work.PeriodicWorkRequestBuilder
import androidx.work.WorkManager
import net.familyphotosync.app.data.ServerConfig
import java.util.concurrent.TimeUnit

/**
 * Schedules the automatic backup (spec §2.2).
 *
 * Automatic runs happen only when **both** switches agree: the phone's own
 * `automaticSyncEnabled` (off by default) and the server-side per-device schedule. Manual runs
 * ("Back up now", "Delete verified copies") always work.
 */
object SyncScheduler {

    private const val UNIQUE_PERIODIC = "family-photo-sync-periodic"
    private const val UNIQUE_NOW = "family-photo-sync-now"

    fun schedule(context: Context, config: ServerConfig?) {
        val workManager = WorkManager.getInstance(context)

        if (config == null || !config.automaticSyncEnabled || !config.schedule.enabled) {
            workManager.cancelUniqueWork(UNIQUE_PERIODIC)
            return
        }

        val constraints = Constraints.Builder()
            .setRequiredNetworkType(NetworkType.UNMETERED)
            .setRequiresBatteryNotLow(true)
            .build()

        val request = PeriodicWorkRequestBuilder<SyncWorker>(
            SchedulePlanner.intervalMillis(config.schedule.frequency),
            TimeUnit.MILLISECONDS,
        )
            .setConstraints(constraints)
            .setInitialDelay(SchedulePlanner.nextRunDelayMillis(config.schedule), TimeUnit.MILLISECONDS)
            .addTag(TAG)
            .build()

        workManager.enqueueUniquePeriodicWork(UNIQUE_PERIODIC, ExistingPeriodicWorkPolicy.UPDATE, request)
    }

    fun cancelAutomatic(context: Context) {
        WorkManager.getInstance(context).cancelUniqueWork(UNIQUE_PERIODIC)
    }

    /** Queues an immediate pass (manual "Queue"); works on metered networks too. */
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

    const val TAG = "family-photo-sync"
}
