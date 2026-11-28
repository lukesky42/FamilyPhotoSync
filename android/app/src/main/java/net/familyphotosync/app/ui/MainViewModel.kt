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
import net.familyphotosync.app.data.OnboardingPayload
import net.familyphotosync.app.data.ServerConfig
import net.familyphotosync.app.data.SyncPreferences
import net.familyphotosync.app.media.MediaDeleter
import net.familyphotosync.app.media.MediaItem
import net.familyphotosync.app.media.MediaStoreScanner
import net.familyphotosync.app.sync.SyncEngine
import net.familyphotosync.app.sync.SyncOutcome
import net.familyphotosync.app.sync.SyncProgress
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

    fun dismissNotice() {
        notice = null
    }

    fun refresh() {
        config = prefs.config
        lastSummary = prefs.lastRunSummary
        lastRunAtMs = prefs.lastRunAtMs
        lastError = prefs.lastError
        verifiedCount = prefs.verifiedKeys().size

        viewModelScope.launch {
            deletable = withContext(Dispatchers.IO) {
                val retention = config?.retentionDays ?: 0
                if (retention <= 0 || !net.familyphotosync.app.media.MediaPermissions.hasAccess(getApplication())) {
                    emptyList()
                } else {
                    SyncEngine(getApplication()).deletableItems(scanner.queryCandidates(), retention)
                }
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

        prefs.config = ServerConfig(
            deviceName = payload.name,
            serverUrl = payload.url.trimEnd('/'),
            token = payload.token,
            retentionDays = payload.retentionDays ?: 14,
            preferredSyncHour = 2,
        )
        prefs.lastError = null

        SyncScheduler.schedule(getApplication(), 2)
        notice = "Enrolled as ${payload.name}."
        refresh()
    }

    fun enrolManually(serverUrl: String, token: String, deviceName: String, retentionDays: Int) {
        prefs.config = ServerConfig(
            deviceName = deviceName.trim().ifBlank { "AndroidPhone" },
            serverUrl = serverUrl.trim().trimEnd('/'),
            token = token.trim(),
            retentionDays = retentionDays.coerceAtLeast(0),
            preferredSyncHour = 2,
        )
        prefs.lastError = null

        SyncScheduler.schedule(getApplication(), 2)
        notice = "Enrolled as ${deviceName.trim().ifBlank { "AndroidPhone" }}."
        refresh()
    }

    fun forgetEnrolment() {
        prefs.clearConfig()
        prefs.lastError = null
        notice = "This phone was un-enrolled."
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

    /** Returns the pending system delete request, or <c>null</c> when nothing has to be confirmed. */
    fun deleteVerifiedCopies(): android.app.PendingIntent? {
        val items = deletable
        if (items.isEmpty()) {
            notice = "No verified item is older than the retention window."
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
                notice = "No verified item is older than the retention window."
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

    private fun OnboardingPayload.serverUrlBlank() = url.isBlank()
}
