package net.familyphotosync.app.ui

import android.app.Application
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import net.familyphotosync.app.data.EnrolmentPolicy
import net.familyphotosync.app.data.OnboardingPayload
import net.familyphotosync.app.data.ServerConfig
import net.familyphotosync.app.data.SyncLogCodec
import net.familyphotosync.app.data.SyncLogEntry
import net.familyphotosync.app.data.SyncLogStore
import net.familyphotosync.app.data.SyncPreferences
import net.familyphotosync.app.media.MediaDeleter
import net.familyphotosync.app.media.MediaItem
import net.familyphotosync.app.media.MediaStoreScanner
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

    var syncState by mutableStateOf<SyncUiState>(SyncUiState.Idle)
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
        logEntries = logStore.entries()

        viewModelScope.launch {
            deletable = withContext(Dispatchers.IO) {
                if (!net.familyphotosync.app.media.MediaPermissions.hasAccess(getApplication())) {
                    emptyList()
                } else {
                    val known = prefs.verifiedKeys()
                    scanner.queryCandidates().filter { it.ledgerKey in known }
                }
            }
        }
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

        if (syncState is SyncUiState.Running) return

        syncState = SyncUiState.Running(SyncProgress(phase = "Starting backup"))

        viewModelScope.launch {
            val outcome = withContext(Dispatchers.IO) {
                SyncEngine(getApplication()).run { progress ->
                    syncState = SyncUiState.Running(progress)
                }
            }

            syncState = if (outcome.success || outcome.error != null) {
                SyncUiState.Finished(outcome)
            } else {
                SyncUiState.Failed(outcome.error ?: "Backup failed.")
            }

            refresh()
        }
    }

    fun scheduleBackgroundSync() {
        SyncScheduler.runNow(getApplication())
        notice = "A background backup pass was queued."
    }

    /** Manual action: returns the system delete request for every verified copy on this phone. */
    fun deleteVerifiedCopies(): android.app.PendingIntent? {
        val items = deletable
        if (items.isEmpty()) {
            notice = "No verified copy is left on this phone."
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
                notice = "No verified copy is left on this phone."
                null
            }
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

    private fun OnboardingPayload.serverUrlBlank() = url.isBlank()
}

