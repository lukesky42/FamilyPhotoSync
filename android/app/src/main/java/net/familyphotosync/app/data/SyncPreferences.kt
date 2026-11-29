package net.familyphotosync.app.data

import android.content.Context
import androidx.core.content.edit
import kotlinx.serialization.json.Json

/**
 * Local state: server configuration, the verified-asset ledger and the last run summary.
 *
 * The ledger records which MediaStore entries the server has confirmed so that
 *  * already backed-up items are skipped on the next run, and
 *  * local deletion only ever touches confirmed copies (spec §1).
 */
class SyncPreferences(context: Context) {

    private val prefs = context.getSharedPreferences(PreferencesName, Context.MODE_PRIVATE)
    private val json = Json { ignoreUnknownKeys = true; encodeDefaults = true }

    var config: ServerConfig?
        get() = prefs.getString(KEY_CONFIG, null)?.let { raw ->
            runCatching { json.decodeFromString<ServerConfig>(raw) }.getOrNull()
        }
        set(value) = prefs.edit {
            if (value == null) remove(KEY_CONFIG) else putString(KEY_CONFIG, json.encodeToString(value))
        }

    val isConfigured: Boolean
        get() = config != null

    fun clearConfig() = prefs.edit { remove(KEY_CONFIG) }

    /** Drops every "server confirmed this" marker; the next run verifies each file again. */
    fun forgetAllVerified() = prefs.edit {
        remove(KEY_VERIFIED)
        remove(KEY_VERIFIED_AT)
    }

    /** `"<id>:<dateTakenMs>"` keys are stable across MediaStore re-indexing. */
    fun verifiedKeys(): Set<String> {
        val raw = prefs.getString(KEY_VERIFIED, null) ?: return emptySet()
        return runCatching { json.decodeFromString<Set<String>>(raw) }.getOrDefault(emptySet())
    }

    fun markVerified(keys: Collection<String>, timestampMs: Long) {
        if (keys.isEmpty()) return

        val merged = verifiedKeys() + keys
        val timestamps = HashMap(verifiedAtMap())
        keys.forEach { timestamps[it] = timestampMs }

        prefs.edit {
            putString(KEY_VERIFIED, json.encodeToString(merged))
            putString(KEY_VERIFIED_AT, json.encodeToString(timestamps))
        }
    }

    fun forgetVerified(keys: Collection<String>) {
        if (keys.isEmpty()) return

        val remaining = verifiedKeys() - keys.toSet()
        val timestamps = HashMap(verifiedAtMap())
        keys.forEach { timestamps.remove(it) }

        prefs.edit {
            putString(KEY_VERIFIED, json.encodeToString(remaining))
            putString(KEY_VERIFIED_AT, json.encodeToString(timestamps))
        }
    }

    private fun verifiedAtMap(): Map<String, Long> {
        val raw = prefs.getString(KEY_VERIFIED_AT, null) ?: return emptyMap()
        return runCatching { json.decodeFromString<Map<String, Long>>(raw) }.getOrDefault(emptyMap())
    }

    /** Retention rules edited in the app; missing or unreadable values fall back to the defaults. */
    var localPolicy: LocalPolicy
        get() = prefs.getString(KEY_LOCAL_POLICY, null)?.let { raw ->
            runCatching { json.decodeFromString<LocalPolicy>(raw) }.getOrNull()
        }?.normalized() ?: LocalPolicy()
        set(value) = prefs.edit {
            putString(KEY_LOCAL_POLICY, json.encodeToString(value.normalized()))
        }

    var lastRunSummary: String?
        get() = prefs.getString(KEY_LAST_SUMMARY, null)
        set(value) = prefs.edit { putString(KEY_LAST_SUMMARY, value) }

    var lastRunAtMs: Long
        get() = prefs.getLong(KEY_LAST_RUN_AT, 0L)
        set(value) = prefs.edit { putLong(KEY_LAST_RUN_AT, value) }

    var lastError: String?
        get() = prefs.getString(KEY_LAST_ERROR, null)
        set(value) = prefs.edit { putString(KEY_LAST_ERROR, value) }

    internal companion object {
        /** Shared `SharedPreferences` file holding the config, the ledger and the upload log. */
        const val PreferencesName = "family_photo_sync"

        const val KEY_CONFIG = "config"
        const val KEY_VERIFIED = "verified_keys"
        const val KEY_VERIFIED_AT = "verified_at"
        const val KEY_LOCAL_POLICY = "local_policy"
        const val KEY_LAST_SUMMARY = "last_summary"
        const val KEY_LAST_RUN_AT = "last_run_at"
        const val KEY_LAST_ERROR = "last_error"
    }
}