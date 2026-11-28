package net.familyphotosync.app.work

import android.Manifest
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.content.pm.ServiceInfo
import android.os.Build
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import androidx.work.CoroutineWorker
import androidx.work.ForegroundInfo
import androidx.work.WorkerParameters
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import net.familyphotosync.app.R
import net.familyphotosync.app.data.SyncLogEntry
import net.familyphotosync.app.data.SyncLogKind
import net.familyphotosync.app.data.SyncLogStore
import net.familyphotosync.app.data.SyncPreferences
import net.familyphotosync.app.media.MediaPermissions
import net.familyphotosync.app.sync.SyncEngine
import net.familyphotosync.app.sync.SyncProgress
import net.familyphotosync.app.ui.MainActivity

/**
 * Daily backup promoted to a foreground data-sync service so Android does not kill a
 * multi-gigabyte upload when the screen turns off (spec §2.2).
 */
class SyncWorker(
    context: Context,
    params: WorkerParameters,
) : CoroutineWorker(context, params) {

    override suspend fun doWork(): Result = SyncRunner.run(applicationContext) { progress ->
        runCatching { setForegroundAsync(createForegroundInfo(progress)) }
    }

    private fun createForegroundInfo(progress: SyncProgress): ForegroundInfo {
        val notification = SyncNotifications.progressNotification(
            applicationContext,
            progress.currentFile?.let { "Backing up $it" } ?: progress.phase,
            progress.fraction,
        )

        return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            ForegroundInfo(
                SyncNotifications.PROGRESS_ID,
                notification,
                ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC,
            )
        } else {
            ForegroundInfo(SyncNotifications.PROGRESS_ID, notification)
        }
    }
}

/** Shared by the worker and the in-app "Back up now" action. */
object SyncRunner {

    suspend fun run(context: Context, onProgress: (SyncProgress) -> Unit): androidx.work.ListenableWorker.Result {
        val prefs = SyncPreferences(context)

        if (prefs.config == null) {
            prefs.lastError = "This phone is not enrolled yet. Scan the QR code from the server."
            logRunError(context, prefs.lastError!!)
            return androidx.work.ListenableWorker.Result.success()
        }

        if (!MediaPermissions.hasAccess(context)) {
            prefs.lastError = "Photo and video access is required before a backup can run."
            logRunError(context, prefs.lastError!!)
            SyncNotifications.postCleanupReminder(context, 0, missingPermission = true)
            return androidx.work.ListenableWorker.Result.success()
        }

        val outcome = withContext(Dispatchers.IO) {
            SyncEngine(context).run(onProgress)
        }

        if (!outcome.success) {
            val retryable = outcome.error?.contains("HTTP 5") == true || outcome.failed > 0
            if (retryable) {
                return androidx.work.ListenableWorker.Result.retry()
            }
        }

        if (outcome.deletableItems.isNotEmpty()) {
            SyncNotifications.postCleanupReminder(context, outcome.deletableItems.size)
        }

        return androidx.work.ListenableWorker.Result.success()
    }

    private fun logRunError(context: Context, message: String) {
        SyncLogStore(context).add(
            SyncLogEntry(
                atMs = System.currentTimeMillis(),
                kind = SyncLogKind.RunError,
                message = message,
            ),
        )
    }
}

object SyncNotifications {

    const val PROGRESS_ID = 1001
    const val CLEANUP_ID = 1002
    private const val CHANNEL_SYNC = "sync"
    private const val CHANNEL_CLEANUP = "cleanup"

    fun ensureChannels(context: Context) {
        val manager = context.getSystemService(NotificationManager::class.java) ?: return
        manager.createNotificationChannel(
            NotificationChannel(CHANNEL_SYNC, context.getString(R.string.notification_channel_sync), NotificationManager.IMPORTANCE_LOW).apply {
                description = "Progress of the daily photo and video backup"
            },
        )
        manager.createNotificationChannel(
            NotificationChannel(CHANNEL_CLEANUP, context.getString(R.string.notification_channel_cleanup), NotificationManager.IMPORTANCE_DEFAULT).apply {
                description = "Reminders that verified originals can be removed from the phone"
            },
        )
    }

    fun progressNotification(context: Context, text: String, fraction: Float) =
        NotificationCompat.Builder(context, CHANNEL_SYNC)
            .setSmallIcon(R.drawable.ic_launcher)
            .setContentTitle("FamilyPhotoSync")
            .setContentText(text)
            .setProgress(100, (fraction * 100).toInt().coerceIn(0, 100), fraction <= 0f)
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setContentIntent(openApp(context))
            .build()

    fun postCleanupReminder(context: Context, count: Int, missingPermission: Boolean = false) {
        ensureChannels(context)

        val text = when {
            missingPermission -> "Grant photo and video access to start backing up."
            count > 0 -> "$count verified item(s) older than the retention window can be removed from this phone."
            else -> return
        }

        val notification = NotificationCompat.Builder(context, CHANNEL_CLEANUP)
            .setSmallIcon(R.drawable.ic_launcher)
            .setContentTitle("FamilyPhotoSync")
            .setContentText(text)
            .setStyle(NotificationCompat.BigTextStyle().bigText(text))
            .setAutoCancel(true)
            .setContentIntent(openApp(context))
            .build()

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU &&
            ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) !=
            PackageManager.PERMISSION_GRANTED
        ) {
            return
        }

        try {
            NotificationManagerCompat.from(context).notify(CLEANUP_ID, notification)
        } catch (ex: SecurityException) {
            // Notification permission can be revoked between the check and the post.
        }
    }

    fun cancelProgress(context: Context) {
        runCatching { NotificationManagerCompat.from(context).cancel(PROGRESS_ID) }
    }

    private fun openApp(context: Context): PendingIntent {
        val intent = Intent(context, MainActivity::class.java).apply {
            flags = Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_CLEAR_TOP
        }

        return PendingIntent.getActivity(
            context,
            0,
            intent,
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
        )
    }
}
