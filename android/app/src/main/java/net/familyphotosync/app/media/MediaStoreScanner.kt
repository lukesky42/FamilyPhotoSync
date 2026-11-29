package net.familyphotosync.app.media

import android.content.ContentResolver
import android.content.ContentUris
import android.net.Uri
import android.os.Build
import android.provider.MediaStore
import net.familyphotosync.app.data.ScanScope
import java.time.Instant
import java.time.LocalDateTime
import java.time.ZoneId

data class MediaItem(
    val id: Long,
    val uri: Uri,
    val displayName: String,
    val sizeBytes: Long,
    val dateTakenMs: Long,
    val isVideo: Boolean,
) {
    /** Ledger key; stable across MediaStore re-indexing. */
    val ledgerKey: String get() = MediaIdentity.ledgerKey(id, dateTakenMs)

    /** Wall-clock capture time used by the server for the {YYYY}/{MM}/{DD} folders. */
    val captureDateLocal: LocalDateTime get() = MediaIdentity.captureDateLocal(dateTakenMs)
}

/** Pure helpers so the ledger/date rules stay unit-testable without an Android runtime. */
object MediaIdentity {

    fun ledgerKey(id: Long, dateTakenMs: Long): String = "$id:$dateTakenMs"

    fun captureDateLocal(dateTakenMs: Long): LocalDateTime =
        Instant.ofEpochMilli(dateTakenMs).atZone(ZoneId.systemDefault()).toLocalDateTime()
}

/**
 * The folder rules behind *Settings → On this phone → What to back up*. Pure Kotlin so the rules
 * are unit-tested; both `RELATIVE_PATH` (API 29+) and the legacy absolute `_data` path are split into
 * directory segments, so the same rule works on every supported release.
 */
object MediaScope {

    private const val DCIM = "DCIM"
    private const val SCREENSHOTS = "Screenshots"

    fun matches(path: String?, scope: ScanScope): Boolean {
        if (scope == ScanScope.ALL_MEDIA) return true

        val segments = path
            ?.trim()
            ?.takeIf { it.isNotEmpty() }
            ?.replace('\\', '/')
            ?.split('/')
            ?.filter { it.isNotEmpty() }
            ?: return false

        if (segments.any { it.equals(SCREENSHOTS, ignoreCase = true) }) {
            return scope == ScanScope.CAMERA_ROLL_AND_SCREENSHOTS
        }

        return segments.any { it.equals(DCIM, ignoreCase = true) }
    }
}

/**
 * Reads original-quality photos and videos from MediaStore (spec §2.2). Items are returned
 * oldest first so the oldest data is archived (and can then be deleted) first.
 */
class MediaStoreScanner(private val resolver: ContentResolver) {

    fun queryCandidates(
        includeVideos: Boolean = true,
        scope: ScanScope = ScanScope.CAMERA_ROLL,
    ): List<MediaItem> {
        val items = ArrayList<MediaItem>()
        items += queryCollection(MediaStore.Images.Media.EXTERNAL_CONTENT_URI, isVideo = false, scope = scope)

        if (includeVideos) {
            items += queryCollection(MediaStore.Video.Media.EXTERNAL_CONTENT_URI, isVideo = true, scope = scope)
        }

        return items
            .filter { it.sizeBytes > 0L && it.displayName.isNotBlank() }
            .sortedBy { it.dateTakenMs }
    }

    private fun queryCollection(collection: Uri, isVideo: Boolean, scope: ScanScope): List<MediaItem> {
        // `_data` is the only folder column below API 29; from 29 on `RELATIVE_PATH` is the stable one.
        val folderColumn = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            MediaStore.MediaColumns.RELATIVE_PATH
        } else {
            "_data"
        }

        val projection = arrayOf(
            MediaStore.MediaColumns._ID,
            MediaStore.MediaColumns.DISPLAY_NAME,
            MediaStore.MediaColumns.SIZE,
            MediaStore.MediaColumns.DATE_TAKEN,
            MediaStore.MediaColumns.DATE_ADDED,
            MediaStore.MediaColumns.DATE_MODIFIED,
            MediaStore.MediaColumns.IS_PENDING,
            folderColumn,
        )

        val results = ArrayList<MediaItem>()

        resolver.query(collection, projection, null, null, "${MediaStore.MediaColumns.DATE_TAKEN} ASC, ${MediaStore.MediaColumns._ID} ASC")
            ?.use { cursor ->
                val idIndex = cursor.getColumnIndexOrThrow(MediaStore.MediaColumns._ID)
                val nameIndex = cursor.getColumnIndexOrThrow(MediaStore.MediaColumns.DISPLAY_NAME)
                val sizeIndex = cursor.getColumnIndexOrThrow(MediaStore.MediaColumns.SIZE)
                val takenIndex = cursor.getColumnIndexOrThrow(MediaStore.MediaColumns.DATE_TAKEN)
                val addedIndex = cursor.getColumnIndexOrThrow(MediaStore.MediaColumns.DATE_ADDED)
                val modifiedIndex = cursor.getColumnIndexOrThrow(MediaStore.MediaColumns.DATE_MODIFIED)
                val pendingIndex = cursor.getColumnIndex(MediaStore.MediaColumns.IS_PENDING)
                val folderIndex = cursor.getColumnIndex(folderColumn)

                while (cursor.moveToNext()) {
                    if (pendingIndex >= 0 && !cursor.isNull(pendingIndex) && cursor.getInt(pendingIndex) == 1) {
                        continue
                    }

                    val folder = if (folderIndex >= 0 && !cursor.isNull(folderIndex)) {
                        cursor.getString(folderIndex)
                    } else {
                        null
                    }
                    if (!MediaScope.matches(folder, scope)) continue

                    val id = cursor.getLong(idIndex)
                    val takenMs = when {
                        !cursor.isNull(takenIndex) && cursor.getLong(takenIndex) > 0 -> cursor.getLong(takenIndex)
                        !cursor.isNull(addedIndex) -> cursor.getLong(addedIndex) * 1000L
                        else -> cursor.getLong(modifiedIndex) * 1000L
                    }

                    results += MediaItem(
                        id = id,
                        uri = ContentUris.withAppendedId(collection, id),
                        displayName = cursor.getString(nameIndex) ?: "media-$id",
                        sizeBytes = cursor.getLong(sizeIndex),
                        dateTakenMs = takenMs,
                        isVideo = isVideo,
                    )
                }
            }

        return results
    }

    /** Original (not downscaled) stream for API 29+; the security requirement of the spec. */
    fun openOriginal(item: MediaItem) = resolver.openInputStream(originalUri(item))

    private fun originalUri(item: MediaItem): Uri =
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) MediaStore.setRequireOriginal(item.uri) else item.uri
}
