package net.familyphotosync.app.ui

import android.app.Application
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import net.familyphotosync.app.data.EnrolmentPolicy
import net.familyphotosync.app.data.LocalPolicy
import net.familyphotosync.app.data.OnboardingPayload
import net.familyphotosync.app.data.ScanScope
import net.familyphotosync.app.data.ServerConfig
import net.familyphotosync.app.data.SyncLogCodec
import net.familyphotosync.app.data.SyncLogEntry
import net.familyphotosync.app.data.SyncLogStore
import net.familyphotosync.app.data.SyncPreferences
import net.familyphotosync.app.media.MediaDeleter
import net.familyphotosync.app.media.MediaItem
import net.familyphotosync.app.media.MediaStoreScanner
import net.familyphotosync.app.net.ApiException
import net.familyphotosync.app.net.SyncApiClient
import net.familyphotosync.app.sync.SyncControl
import net.familyphotosync.app.sync.SyncEngine
import net.familyphotosync.app.sync.SyncOutcome
import net.familyphotosync.app.sync.SyncProgress
import net.familyphotosync.app.work.SchedulePlanner
import net.familyphotosync.app.work.SyncScheduler
import kotlinx.serialization.json.Json

sealed interface SyncUiState {
    data object Idle : SyncUiState
    data class Running(val progress: SyncProgress) : SyncUiState
    data class Finished(val outcome: SyncOutcome) : SyncUiState
    data class Failed(val message: String) : SyncUiState
}

class MainViewModel(application: Application) : AndroidViewModel(application) {

    private val prefs = SyncPreferences(application)
    private val logStore = SyncLogStore(application)
    private val scanner = MediaStoreScanner(application.contentResolver)
    private val json = Json { ignoreUnknownKeys = true }

    private var syncJob: Job? = null
    private var activeControl: SyncControl? = null

    var config by mutableStateOf(prefs.config)
        private set

    var lastSummary by mutableStateOf(prefs.lastRunSummary)
        private set

    var lastRunAtMs by mutableStateOf(prefs.lastRunAtMs)
        private set

    var lastError by mutableStateOf(prefs.lastError)
        private set

    var verifiedCount by mutableStateOf(prefs.verifiedKeys().size)
        private set

    /** Retention rules stored on this phone (Settings → *On this phone*). */
    var localPolicy by mutableStateOf(prefs.localPolicy)
        private set

    var syncState by mutableStateOf<SyncUiState>(SyncUiState.Idle)
        private set

    /** True while a running pass is holding at a file boundary after **Pause**. */
    var paused by mutableStateOf(false)
        private set

    var deletable by mutableStateOf<List<MediaItem>>(emptyList())
        private set

    var notice by mutableStateOf<String?>(null)
        private set

    /** Local upload log: newest first, failures only (see `doc/android-client.md`). */
    var logEntries by mutableStateOf<List<SyncLogEntry>>(emptyList())
        private set

    fun dismissNotice() {
        notice = null
    }

    fun refresh() {
        config = prefs.config
        lastSummary = prefs.lastRunSummary
        lastRunAtMs = prefs.lastRunAtMs
        lastError = prefs.lastError
        verifiedCount = prefs.verifiedKeys().size
        localPolicy = prefs.localPolicy
        logEntries = logStore.entries()

        viewModelScope.launch {
            deletable = withContext(Dispatchers.IO) {
                if (!net.familyphotosync.app.media.MediaPermissions.hasAccess(getApplication())) {
                    emptyList()
                } else {
                    val policy = prefs.localPolicy
                    val nowMs = System.currentTimeMillis()
                    val known = prefs.verifiedKeys()
                    // Manual cleanup only guarantees the phone keep window; server retention is
                    // about the automatic reminder.
                    scanner.queryCandidates(scope = policy.scanScope).filter {
                        it.ledgerKey in known &&
                            policy.canDeleteFromDevice(it.displayName, it.dateTakenMs, nowMs, policy.keepDays)
                    }
                }
            }
        }
    }

    /**
     * Persists the phone-only retention rules. Parsing and validation stay here so the Settings
     * fields can stay plain text.
     */
    fun saveLocalPolicy(
        skipPrefix: String,
        keepDays: String,
        ignoreOlderThanDays: String,
        scanScope: ScanScope,
    ) {
        val keep = keepDays.trim().toIntOrNull()
        if (keep == null || keep < 0) {
            notice = "Keep days must be a whole number of days (0 or more)."
            return
        }

        val cutoffInput = ignoreOlderThanDays.trim()
        val cutoff = if (cutoffInput.isEmpty()) LocalPolicy.DISABLED_AGE_CUTOFF else cutoffInput.toIntOrNull()
        if (cutoff == null || (cutoff != LocalPolicy.DISABLED_AGE_CUTOFF && cutoff < 1)) {
            notice = "The ignore window must be -1 (off) or at least 1 day."
            return
        }

        val updated = LocalPolicy(
            skipPrefix = skipPrefix,
            keepDays = keep,
            ignoreOlderThanDays = cutoff,
            scanScope = scanScope,
        ).normalized()

        prefs.localPolicy = updated
        notice = buildString {
            append("On-device policy saved: back up ${updated.scanScope.label.lowercase()}")
            append(", keep the newest $keep day(s)")
            if (updated.skipPrefix.isNotEmpty()) append(", never delete '${updated.skipPrefix}…' files")
            append(
                if (updated.ignoreOlderThanDays < 0) {
                    ", no age cutoff."
                } else {
                    ", ignore media older than ${updated.ignoreOlderThanDays} day(s)."
                },
            )
        }
        refresh()
    }

    /** Phone-side switch; the server schedule must also be enabled for automatic runs. */
    fun setAutomaticSync(enabled: Boolean) {
        val current = prefs.config
        if (current == null) {
            notice = "Scan the onboarding QR code first."
            return
        }

        val updated = current.copy(automaticSyncEnabled = enabled)
        prefs.config = updated
        SyncScheduler.schedule(getApplication(), updated)

        notice = when {
            !enabled -> "Automatic backup disabled on this phone. Manual backup still works."
            !updated.schedule.enabled ->
                "Automatic backup is on here, but the server schedule for this device is off — enable it in the server's Devices page."
            else -> "Automatic backup on: ${SchedulePlanner.describe(updated.schedule)} while on Wi-Fi."
        }

        refresh()
    }

    /** Saves the device's full NAS target path; blank resets to the server's configured share. */
    fun saveNasTargetRoot(raw: String) {
        val current = prefs.config
        if (current == null) {
            notice = "Scan the onboarding QR code first."
            return
        }

        val value = raw.trim().ifBlank { null }

        viewModelScope.launch {
            try {
                val response = withContext(Dispatchers.IO) {
                    SyncApiClient().updateTargetNasRoot(current, value)
                }

                prefs.config = current.copy(
                    targetNasRoot = response.targetNasRoot,
                    targetNasRootEffective = response.targetNasRootEffective,
                    targetSubfolder = response.targetSubfolder ?: current.targetSubfolder,
                )

                notice = if (response.targetNasRoot.isNullOrBlank()) {
                    "NAS target path reset: this phone uses the server share " +
                        "(${response.targetNasRootEffective})."
                } else {
                    "NAS target path saved: ${response.targetNasRootEffective}."
                }

                refresh()
            } catch (ex: ApiException) {
                notice = ex.message ?: "The server rejected the NAS target path."
            } catch (ex: Exception) {
                notice = "Could not save the NAS target path: ${ex.message ?: ex.javaClass.simpleName}"
            }
        }
    }

    fun enrolFromQr(raw: String) {
        val payload = runCatching { json.decodeFromString<OnboardingPayload>(raw) }.getOrNull()
        if (payload == null) {
            notice = "This QR code is not a FamilyPhotoSync onboarding code."
            return
        }

        if (payload.serverUrlBlank()) {
            notice = "The QR code does not contain a server URL."
            return
        }

        applyEnrolment(
            ServerConfig(
                deviceName = payload.name,
                serverUrl = payload.url,
                token = payload.token,
                retentionDays = payload.retentionDays ?: 14,
                targetNasRoot = payload.targetNasRoot,
                targetNasRootEffective = payload.targetNasRoot,
                targetSubfolder = payload.targetSubfolder,
            ),
            "Enrolled as ${payload.name}.",
        )
    }

    fun enrolManually(serverUrl: String, token: String, deviceName: String, retentionDays: Int) {
        val name = deviceName.trim().ifBlank { "AndroidPhone" }

        applyEnrolment(
            ServerConfig(
                deviceName = name,
                serverUrl = serverUrl.trim(),
                token = token.trim(),
                retentionDays = retentionDays.coerceAtLeast(0),
            ),
            "Enrolled as $name.",
        )
    }

    /**
     * Re-pointing the phone at another server (or another device record) invalidates the local
     * ledger: without this the client would skip every file as "already backed up" on a server
     * that has never seen them.
     */
    private fun applyEnrolment(next: ServerConfig, successMessage: String) {
        val normalised = next.copy(serverUrl = next.serverUrl.trimEnd('/'))
        val previous = prefs.config
        val resetHistory = EnrolmentPolicy.shouldResetHistory(previous, normalised)

        if (resetHistory) {
            prefs.forgetAllVerified()
            // Failures recorded against the previous server/token would be misleading now.
            logStore.clear()
        }

        prefs.config = normalised
        prefs.lastError = null

        SyncScheduler.schedule(getApplication(), normalised)

        notice = if (resetHistory) {
            "$successMessage Different server or token detected — sync history reset, every file will be verified again."
        } else {
            successMessage
        }

        refresh()
    }

    fun forgetEnrolment() {
        prefs.clearConfig()
        prefs.forgetAllVerified()
        prefs.lastError = null
        logStore.clear()
        notice = "This phone was un-enrolled and its sync history was cleared."
        refresh()
    }

    fun syncNow() {
        if (config == null) {
            notice = "Scan the onboarding QR code first."
            return
        }

        if (syncJob?.isActive == true || syncState is SyncUiState.Running) return

        val control = SyncControl()
        activeControl = control
        paused = false
        syncState = SyncUiState.Running(SyncProgress(phase = "Starting backup"))

        syncJob = viewModelScope.launch {
            try {
                val outcome = withContext(Dispatchers.IO) {
                    SyncEngine(getApplication()).run(
                        onProgress = { progress -> syncState = SyncUiState.Running(progress) },
                        control = control,
                    )
                }

                syncState = when {
                    outcome.stopped || outcome.success -> SyncUiState.Finished(outcome)
                    outcome.error != null -> SyncUiState.Failed(outcome.error)
                    else -> SyncUiState.Finished(outcome)
                }
            } finally {
                activeControl = null
                syncJob = null
                paused = false
                refresh()
            }
        }
    }

    /** Lets the current file finish, then holds the pass until [resumeSync] or [stopSync]. */
    fun pauseSync() {
        val control = activeControl ?: return
        control.pause()
        paused = true
    }

    fun resumeSync() {
        val control = activeControl ?: return
        control.resume()
        paused = false
    }

    /**
     * Aborts the in-flight upload and ends the pass; any pass queued through WorkManager is
     * cancelled too so nothing restarts in the background.
     */
    fun stopSync() {
        val control = activeControl
        paused = false
        control?.stop()
        SyncScheduler.cancelNow(getApplication())
        notice = "Backup stopped."
    }

    fun scheduleBackgroundSync() {
        SyncScheduler.runNow(getApplication())
        notice = "A background backup pass was queued."
    }

    /** Manual action: returns the system delete request for the verified copies that are eligible. */
    fun deleteVerifiedCopies(): android.app.PendingIntent? {
        val items = deletable
        if (items.isEmpty()) {
            notice = noEligibleCleanupMessage()
            return null
        }

        return when (val result = MediaDeleter.delete(getApplication(), items)) {
            is MediaDeleter.Result.NeedsConsent -> MediaDeleter.createDeleteRequest(getApplication(), result.uris)
            is MediaDeleter.Result.Deleted -> {
                prefs.forgetVerified(result.keys)
                notice = "${result.count} local file(s) removed."
                refresh()
                null
            }
            MediaDeleter.Result.NothingToDo -> {
                notice = noEligibleCleanupMessage()
                null
            }
        }
    }

    private fun noEligibleCleanupMessage(): String {
        if (verifiedCount == 0) return "No verified copy is left on this phone."

        val policy = localPolicy
        return buildString {
            append("Nothing is eligible yet: the newest ${policy.keepDays} day(s) stay on this phone")
            if (policy.skipPrefix.isNotEmpty()) append(" and '${policy.skipPrefix}…' files are never deleted")
            append('.')
        }
    }

    fun onDeleteConfirmed() {
        prefs.forgetVerified(deletable.map { it.ledgerKey })
        notice = "${deletable.size} local file(s) removed from this phone."
        refresh()
    }

    fun onDeleteCancelled() {
        notice = "Local cleanup cancelled."
    }

    fun clearLog() {
        logStore.clear()
        logEntries = emptyList()
        notice = "Upload log cleared."
    }

    /** Plain-text dump for the *Copy* button, using the phone's date/time format. */
    fun logText(timestamp: (Long) -> String): String = SyncLogCodec.dump(logEntries, timestamp)

    override fun onCleared() {
        // Leaving the app must abort an in-flight upload instead of finishing it headless.
        activeControl?.stop()
        super.onCleared()
    }

    private fun OnboardingPayload.serverUrlBlank() = url.isBlank()
}

