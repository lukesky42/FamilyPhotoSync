package net.familyphotosync.app.sync

import android.content.Context
import net.familyphotosync.app.data.LocalPolicy
import net.familyphotosync.app.data.ScanScope
import net.familyphotosync.app.data.ServerConfig
import net.familyphotosync.app.data.SyncLogEntry
import net.familyphotosync.app.data.SyncLogKind
import net.familyphotosync.app.data.SyncLogStore
import net.familyphotosync.app.data.SyncPreferences
import net.familyphotosync.app.data.SyncReportRequest
import net.familyphotosync.app.media.MediaItem
import net.familyphotosync.app.media.MediaStoreScanner
import net.familyphotosync.app.net.ApiException
import net.familyphotosync.app.net.SyncApiClient
import net.familyphotosync.app.work.SyncScheduler
import java.time.Instant

data class SyncProgress(
    val phase: String,
    val total: Int = 0,
    val processed: Int = 0,
    val uploaded: Int = 0,
    val duplicated: Int = 0,
    val failed: Int = 0,
    val currentFile: String? = null,
    val bytesDone: Long = 0,
    val bytesTotal: Long = 0,
) {
    val fraction: Float
        get() = when {
            total <= 0 -> 0f
            bytesTotal > 0 && processed == total - 1 -> (bytesDone.toFloat() / bytesTotal.toFloat()).coerceIn(0f, 1f)
            else -> (processed.toFloat() / total.toFloat()).coerceIn(0f, 1f)
        }
}

data class SyncOutcome(
    val success: Boolean,
    val scanned: Int = 0,
    val uploaded: Int = 0,
    val duplicated: Int = 0,
    val failed: Int = 0,
    val error: String? = null,
    val summary: String = "",
    val deletableItems: List<MediaItem> = emptyList(),
    val stopped: Boolean = false,
)

/**
 * Runs one backup pass: policy -> scan -> hash/verify -> stream upload -> ledger (spec §1, §3.3).
 *
 * Local deletion is intentionally *not* performed here: on Android 11+ removing another app's
 * media requires a user confirmation dialog, so the caller receives [SyncOutcome.deletableItems]
 * and [net.familyphotosync.app.media.MediaDeleter] drives the consent-based batch delete.
 */
class SyncEngine(
    private val context: Context,
    private val api: SyncApiClient = SyncApiClient(),
    private val prefs: SyncPreferences = SyncPreferences(context),
    private val log: SyncLogStore = SyncLogStore(context),
) {
    private val scanner = MediaStoreScanner(context.contentResolver)

    suspend fun run(
        onProgress: (SyncProgress) -> Unit = {},
        control: SyncControl = SyncControl(),
    ): SyncOutcome {
        val config = prefs.config
            ?: return SyncOutcome(false, error = "This phone is not enrolled yet. Scan the QR code from the server.")

        var retentionDays = config.retentionDays
        var scanned = 0
        var uploaded = 0
        var duplicated = 0
        var failed = 0
        var total = 0
        var processed = 0

        try {
            onProgress(SyncProgress(phase = "Contacting ${config.serverUrl}"))
            runCatching { api.heartbeat(config) }

            val policy = api.fetchPolicy(config)
            retentionDays = policy.retentionDays

            val syncedConfig = config.copy(
                schedule = policy.schedule,
                targetNasRoot = policy.targetNasRoot,
                targetNasRootEffective = policy.targetNasRootEffective ?: config.targetNasRootEffective,
                targetSubfolder = policy.targetSubfolder ?: config.targetSubfolder,
            )

            if (syncedConfig != config) {
                prefs.config = syncedConfig
                if (syncedConfig.schedule != config.schedule) {
                    SyncScheduler.schedule(context, syncedConfig)
                }
            }

            onProgress(SyncProgress(phase = "Scanning device media"))
            val localPolicy = prefs.localPolicy
            val nowMs = System.currentTimeMillis()
            val allItems = scanner.queryCandidates(scope = localPolicy.scanScope)
            // Media older than the phone-side age cutoff is not even hashed or uploaded.
            val items = allItems.filter { localPolicy.shouldScan(it.dateTakenMs, nowMs) }
            scanned = items.size

            val known = prefs.verifiedKeys()
            val pending = items.filterNot { it.ledgerKey in known }

            if (pending.isEmpty()) {
                prefs.lastError = null
                val deletable = deletableItems(allItems, retentionDays, localPolicy, nowMs)
                val summary = when {
                    allItems.isEmpty() && localPolicy.scanScope == ScanScope.ALL_MEDIA ->
                        "No photos or videos on this device."
                    allItems.isEmpty() ->
                        "No photos or videos found for '${localPolicy.scanScope.label}'."
                    scanned == 0 ->
                        "Nothing has been checked: every item is older than the " +
                            "${localPolicy.ignoreOlderThanDays} day ignore window."
                    else -> "Everything is already backed up."
                }
                reportPass(config, scanned, uploaded, duplicated, failed, summary)

                return SyncOutcome(
                    success = true,
                    scanned = scanned,
                    summary = summary,
                    deletableItems = deletable,
                )
            }

            val totalBytes = pending.sumOf { it.sizeBytes }
            var bytesDone = 0L
            total = pending.size

            for (item in pending) {
                control.checkpoint()

                val progress = SyncProgress(
                    phase = "Backing up",
                    total = pending.size,
                    processed = processed,
                    uploaded = uploaded,
                    duplicated = duplicated,
                    failed = failed,
                    currentFile = item.displayName,
                    bytesDone = bytesDone,
                    bytesTotal = totalBytes,
                )
                onProgress(progress)

                try {
                    val sha256 = api.computeSha256(context.contentResolver, item.uri)
                    var reportedBytes = 0L
                    var reportedAt = 0L

                    // A stop pressed while hashing must not start a needless upload.
                    control.checkpoint()

                    val remote = try {
                        api.verifyRemote(config, sha256)
                    } catch (ex: kotlinx.coroutines.CancellationException) {
                        throw ex
                    } catch (ex: Exception) {
                        null
                    }

                    // Do not start a new upload when Stop arrived during the verify round-trip.
                    control.checkpoint()

                    if (remote?.exists == true) {
                        prefs.markVerified(listOf(item.ledgerKey), System.currentTimeMillis())
                        duplicated++
                    } else {
                        val response = control.cancellable {
                            api.upload(
                                config = config,
                                resolver = context.contentResolver,
                                uri = item.uri,
                                fileName = item.displayName,
                                sizeBytes = item.sizeBytes,
                                capturedAtLocal = item.captureDateLocal.format(SyncApiClient.CapturedAtFormat),
                                sha256 = sha256,
                                onProgress = { written ->
                                    // One notification update per 8 MB / 2 s keeps the foreground
                                    // notification cheap during multi-gigabyte video uploads.
                                    val now = System.currentTimeMillis()
                                    if (written - reportedBytes >= PROGRESS_STEP_BYTES || now - reportedAt >= PROGRESS_STEP_MS) {
                                        reportedBytes = written
                                        reportedAt = now
                                        onProgress(progress.copy(bytesDone = bytesDone + written))
                                    }
                                },
                            )
                        }

                        when (response.status) {
                            "stored", "duplicate" -> {
                                prefs.markVerified(listOf(item.ledgerKey), System.currentTimeMillis())
                                if (response.status == "stored") uploaded++ else duplicated++
                            }
                            else -> {
                                failed++
                                recordFailure(
                                    item = item,
                                    statusCode = 0,
                                    message = response.message ?: "The server answered '${response.status}'.",
                                )
                            }
                        }
                    }
                } catch (ex: kotlinx.coroutines.CancellationException) {
                    // SyncStoppedException is a CancellationException too; run() turns it into a
                    // partial "stopped" outcome.
                    throw ex
                } catch (ex: ApiException) {
                    if (control.isStopped) throw SyncStoppedException()
                    failed++
                    recordFailure(item = item, statusCode = ex.statusCode, message = FailureMessages.describe(ex))
                    if (ex.statusCode == 401) {
                        // Token revoked/rotated: stop hammering the server.
                        prefs.lastError = "The device token was rejected. Re-scan the onboarding QR code."
                        throw ex
                    }
                } catch (ex: Exception) {
                    if (control.isStopped) throw SyncStoppedException()
                    failed++
                    recordFailure(item = item, statusCode = 0, message = FailureMessages.describe(ex))
                }

                processed++
                bytesDone += item.sizeBytes
                onProgress(
                    SyncProgress(
                        phase = "Backing up",
                        total = pending.size,
                        processed = processed,
                        uploaded = uploaded,
                        duplicated = duplicated,
                        failed = failed,
                        currentFile = item.displayName,
                        bytesDone = bytesDone,
                        bytesTotal = totalBytes,
                    )
                )
            }

            val summary = buildString {
                append("$uploaded uploaded, $duplicated already archived")
                if (failed > 0) append(", $failed failed")
            }

            prefs.lastRunSummary = summary
            prefs.lastRunAtMs = System.currentTimeMillis()
            prefs.lastError = if (failed > 0) "$failed item(s) could not be backed up." else null

            reportPass(config, scanned, uploaded, duplicated, failed, prefs.lastError)

            return SyncOutcome(
                success = failed == 0,
                scanned = scanned,
                uploaded = uploaded,
                duplicated = duplicated,
                failed = failed,
                summary = summary,
                deletableItems = deletableItems(allItems, retentionDays, localPolicy, nowMs),
            )
        } catch (ex: SyncStoppedException) {
            return stopped(scanned, total, processed, uploaded, duplicated, failed)
        } catch (ex: kotlinx.coroutines.CancellationException) {
            throw ex
        } catch (ex: Exception) {
            return fail(FailureMessages.describe(ex))
        }
    }

    /** Partial result for a pass the user stopped: no report email, but the ledger stays accurate. */
    private fun stopped(
        scanned: Int,
        total: Int,
        processed: Int,
        uploaded: Int,
        duplicated: Int,
        failed: Int,
    ): SyncOutcome {
        val summary = buildString {
            if (total <= 0) {
                append("Stopped before any file was checked.")
            } else {
                append("Stopped after $processed of $total item(s)")
                append(": $uploaded uploaded, $duplicated already archived")
                if (failed > 0) append(", $failed failed")
            }
        }

        prefs.lastRunSummary = summary
        prefs.lastRunAtMs = System.currentTimeMillis()
        prefs.lastError = null

        return SyncOutcome(
            success = false,
            stopped = true,
            scanned = scanned,
            uploaded = uploaded,
            duplicated = duplicated,
            failed = failed,
            summary = summary,
        )
    }

    /**
     * Verified items the automatic reminder may offer for deletion: older than both the server
     * retention and the phone-side keep window, and never those protected by the keep prefix.
     */
    fun deletableItems(
        items: List<MediaItem>,
        retentionDays: Int,
        policy: LocalPolicy = prefs.localPolicy,
        nowMs: Long = System.currentTimeMillis(),
    ): List<MediaItem> {
        if (retentionDays <= 0) return emptyList()

        val known = prefs.verifiedKeys()
        val requiredDays = policy.autoCleanupAfterDays(retentionDays)
        return items.filter {
            it.ledgerKey in known &&
                policy.canDeleteFromDevice(it.displayName, it.dateTakenMs, nowMs, requiredDays)
        }
    }

    private fun recordFailure(item: MediaItem, statusCode: Int, message: String) {
        log.add(
            SyncLogEntry(
                atMs = System.currentTimeMillis(),
                kind = SyncLogKind.Failure,
                fileName = item.displayName,
                sizeBytes = item.sizeBytes,
                statusCode = statusCode,
                message = message,
            ),
        )
    }

    /** Best effort: a missing report must never fail the backup itself. */
    private suspend fun reportPass(
        config: ServerConfig,
        scanned: Int,
        uploaded: Int,
        duplicated: Int,
        failed: Int,
        message: String?,
    ) {
        runCatching {
            api.reportSync(
                config,
                SyncReportRequest(
                    scanned = scanned,
                    uploaded = uploaded,
                    duplicated = duplicated,
                    failed = failed,
                    message = message,
                ),
            )
        }
    }

    private suspend fun fail(message: String): SyncOutcome {
        prefs.lastError = message
        prefs.lastRunAtMs = System.currentTimeMillis()
        log.add(
            SyncLogEntry(
                atMs = System.currentTimeMillis(),
                kind = SyncLogKind.RunError,
                message = message,
            ),
        )

        prefs.config?.let { reportPass(it, scanned = 0, uploaded = 0, duplicated = 0, failed = 0, message = message) }

        return SyncOutcome(success = false, error = message)
    }

    companion object {
        private const val PROGRESS_STEP_BYTES = 8L * 1024 * 1024
        private const val PROGRESS_STEP_MS = 2_000L

        fun retentionHorizon(retentionDays: Int): Instant =
            Instant.now().minusSeconds(retentionDays.toLong() * 24 * 60 * 60)
    }
}

private fun ServerConfig.describe() = "$deviceName @ $serverUrl"
