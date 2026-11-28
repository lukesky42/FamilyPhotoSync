package net.familyphotosync.app.media

import android.app.PendingIntent
import android.content.ContentResolver
import android.content.Context
import android.net.Uri
import android.os.Build
import android.provider.MediaStore

/**
 * Deletes local copies that the server has already verified.
 *
 * Android 11+ does not allow silent deletion of media owned by other apps: the platform shows a
 * single confirmation dialog for the whole batch ([createDeleteRequest]). Below API 30 the delete
 * is attempted directly, which works for shares the app may write to.
 */
object MediaDeleter {

    sealed interface Result {
        data class Deleted(val count: Int, val keys: List<String>) : Result
        data class NeedsConsent(val uris: List<Uri>) : Result
        data object NothingToDo : Result
    }

    fun delete(context: Context, items: List<MediaItem>): Result {
        if (items.isEmpty()) return Result.NothingToDo

        return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            Result.NeedsConsent(items.map { it.uri })
        } else {
            val deleted = items.filter { deleteSilently(context.contentResolver, it.uri) }
            Result.Deleted(deleted.size, deleted.map { it.ledgerKey })
        }
    }

    fun createDeleteRequest(context: Context, uris: List<Uri>): PendingIntent? {
        if (uris.isEmpty() || Build.VERSION.SDK_INT < Build.VERSION_CODES.R) return null
        return MediaStore.createDeleteRequest(context.contentResolver, uris)
    }

    private fun deleteSilently(resolver: ContentResolver, uri: Uri): Boolean =
        runCatching { resolver.delete(uri, null, null) > 0 }.getOrDefault(false)
}
