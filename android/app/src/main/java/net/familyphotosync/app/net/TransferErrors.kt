package net.familyphotosync.app.net

import java.io.IOException

/**
 * Classifies transfer failures that the sync layer has to react to.
 *
 * The interesting case is OkHttp's request-body check: the body declares a `Content-Length` and the
 * sink compares it with the bytes actually written (`expected 336134 bytes but received 336304`).
 * That happens when MediaStore's cached `SIZE` is stale — typical for screenshots that were edited
 * or re-saved by another app - and it is recoverable by streaming again without a fixed length.
 */
internal object TransferErrors {

    private val sizeMismatch = Regex("""expected \d+ bytes but received \d+""", RegexOption.IGNORE_CASE)

    fun isSizeMismatch(error: Throwable): Boolean {
        var current: Throwable? = error
        var depth = 0

        while (current != null && depth < 5) {
            val message = current.message
            if (current is IOException && message != null && sizeMismatch.containsMatchIn(message)) {
                return true
            }

            current = current.cause
            depth++
        }

        return false
    }
}
