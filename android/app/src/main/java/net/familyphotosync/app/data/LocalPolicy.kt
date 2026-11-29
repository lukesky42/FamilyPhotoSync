package net.familyphotosync.app.data

import kotlinx.serialization.Serializable
import kotlin.math.max

/** Which MediaStore folders the phone backs up at all (*Settings → On this phone*). */
@Serializable
enum class ScanScope(val label: String) {
    /** Everything under `DCIM` except Screenshots folders: the stock camera output. */
    CAMERA_ROLL("Camera roll only"),

    /** The camera roll plus any `Screenshots` folder (`DCIM/Screenshots`, `Pictures/Screenshots`, …). */
    CAMERA_ROLL_AND_SCREENSHOTS("Camera roll + screenshots"),

    /** Every image and video MediaStore lists, including WhatsApp and other downloads. */
    ALL_MEDIA("Everything"),
}

/**
 * Retention rules that live on the phone only (Settings tab → *On this phone*). They are stored in
 * the local preferences, never sent to or controlled by the server.
 */
@Serializable
data class LocalPolicy(
    /** Files whose display name starts with this (case-insensitive) prefix are never deleted. */
    val skipPrefix: String = DEFAULT_SKIP_PREFIX,
    /** Verified copies younger than this many days are never deleted from the phone. */
    val keepDays: Int = DEFAULT_KEEP_DAYS,
    /** Media older than this many days is not scanned or uploaded at all; `-1` disables it. */
    val ignoreOlderThanDays: Int = DISABLED_AGE_CUTOFF,
    /** Folders that are scanned and uploaded at all; WhatsApp and other downloads are opt-in. */
    val scanScope: ScanScope = ScanScope.CAMERA_ROLL,
) {

    /** Empty prefix disables the protection. */
    fun isKeptOnDevice(displayName: String): Boolean {
        val prefix = skipPrefix.trim()
        return prefix.isNotEmpty() && displayName.startsWith(prefix, ignoreCase = true)
    }

    /** The age cutoff for scanning: items older than the horizon are ignored entirely. */
    fun shouldScan(dateTakenMs: Long, nowMs: Long): Boolean =
        ignoreOlderThanDays < 0 || dateTakenMs >= horizonMs(nowMs, ignoreOlderThanDays)

    /**
     * Days before the automatic cleanup reminder offers a verified copy: the server retention with the
     * phone-side keep window as a floor. A server value of `0` disables the reminder entirely.
     */
    fun autoCleanupAfterDays(serverRetentionDays: Int): Int =
        if (serverRetentionDays > 0) max(serverRetentionDays, keepDays) else keepDays

    /**
     * True when a verified copy may be deleted. [requiredDays] is the hard floor for this action
     * (`keepDays` for the manual cleanup, [autoCleanupAfterDays] for the reminder); `0` removes it.
     */
    fun canDeleteFromDevice(
        displayName: String,
        dateTakenMs: Long,
        nowMs: Long,
        requiredDays: Int,
    ): Boolean {
        if (isKeptOnDevice(displayName)) return false

        return requiredDays <= 0 || dateTakenMs < horizonMs(nowMs, requiredDays)
    }

    fun normalized(): LocalPolicy = copy(
        skipPrefix = skipPrefix.trim(),
        keepDays = keepDays.coerceAtLeast(0),
        ignoreOlderThanDays = if (ignoreOlderThanDays < 0) {
            DISABLED_AGE_CUTOFF
        } else {
            ignoreOlderThanDays.coerceAtLeast(1)
        },
    )

    companion object {
        const val DEFAULT_SKIP_PREFIX = "keep"
        const val DEFAULT_KEEP_DAYS = 60
        const val DISABLED_AGE_CUTOFF = -1

        private const val DAY_MS = 24L * 60 * 60 * 1000

        fun horizonMs(nowMs: Long, days: Int): Long = nowMs - days * DAY_MS
    }
}
