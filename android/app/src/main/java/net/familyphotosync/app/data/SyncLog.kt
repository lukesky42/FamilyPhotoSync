package net.familyphotosync.app.data

import android.content.Context
import androidx.core.content.edit
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json

/** Why a log line exists: one file that could not be backed up, or a pass that stopped early. */
@Serializable
enum class SyncLogKind {
    Failure,
    RunError,
}

/**
 * One entry of the in-app upload log. [fileName] is `null` for run-level errors (a pass that never
 * reached a single file), [count] aggregates repeated failures of the same file with the same
 * message so a retried item does not flood the list.
 */
@Serializable
data class SyncLogEntry(
    val atMs: Long,
    val kind: SyncLogKind = SyncLogKind.Failure,
    val fileName: String? = null,
    val sizeBytes: Long = 0,
    val statusCode: Int = 0,
    val message: String = "",
    val count: Int = 1,
) {
    /** Stable grouping key: the same file failing with the same reason is one line. */
    val mergeKey: String get() = "$kind|$fileName|$message"
}

/**
 * Serialisation and retention rules for the upload log, kept free of Android types so the
 * behaviour is unit-testable. Entries are stored **newest first**.
 */
object SyncLogCodec {

    /** Enough history to reconstruct a bad week without letting the file grow without bound. */
    const val MaxEntries = 200

    private val json = Json { ignoreUnknownKeys = true; encodeDefaults = true }

    fun decode(raw: String?): List<SyncLogEntry> {
        if (raw.isNullOrBlank()) return emptyList()
        return runCatching { json.decodeFromString<List<SyncLogEntry>>(raw) }.getOrDefault(emptyList())
    }

    fun encode(entries: List<SyncLogEntry>): String = json.encodeToString(entries)

    /** Merges [newEntries] into [existing], collapses duplicates and keeps the [max] newest. */
    fun append(
        existing: List<SyncLogEntry>,
        newEntries: Collection<SyncLogEntry>,
        max: Int = MaxEntries,
    ): List<SyncLogEntry> {
        val merged = LinkedHashMap<String, SyncLogEntry>()
        existing.forEach { merge(merged, it) }
        newEntries.forEach { merge(merged, it) }

        return merged.values
            .sortedByDescending { it.atMs }
            .take(max)
    }

    /** Plain-text dump used by the *Copy* button, e.g. to paste a failure into a bug report. */
    fun dump(entries: List<SyncLogEntry>, timestamp: (Long) -> String): String =
        entries.joinToString("\n") { entry ->
            buildString {
                append(timestamp(entry.atMs))
                append("  ")
                append(entry.fileName ?: "(whole backup pass)")
                if (entry.sizeBytes > 0) append(" [").append(entry.sizeBytes).append(" bytes]")
                if (entry.statusCode > 0) append(" HTTP ").append(entry.statusCode)
                if (entry.count > 1) append(" x").append(entry.count)
                append("  ").append(entry.message)
            }
        }

    private fun merge(target: MutableMap<String, SyncLogEntry>, entry: SyncLogEntry) {
        val current = target[entry.mergeKey]
        if (current == null) {
            target[entry.mergeKey] = entry
            return
        }

        val newest = if (entry.atMs >= current.atMs) entry else current
        target[entry.mergeKey] = newest.copy(count = current.count + entry.count)
    }
}

/** JSON list of upload failures, kept in the same `SharedPreferences` file as the ledger. */
class SyncLogStore(context: Context) {

    private val prefs = context.getSharedPreferences(SyncPreferences.PreferencesName, Context.MODE_PRIVATE)

    fun entries(): List<SyncLogEntry> = SyncLogCodec.decode(prefs.getString(KEY_LOG, null))

    fun add(entry: SyncLogEntry) = addAll(listOf(entry))

    fun addAll(entries: Collection<SyncLogEntry>) {
        if (entries.isEmpty()) return

        val updated = SyncLogCodec.append(this.entries(), entries)
        prefs.edit { putString(KEY_LOG, SyncLogCodec.encode(updated)) }
    }

    fun clear() = prefs.edit { remove(KEY_LOG) }

    private companion object {
        const val KEY_LOG = "sync_log"
    }
}
