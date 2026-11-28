package net.familyphotosync.app.sync

import net.familyphotosync.app.net.ApiException
import java.net.UnknownServiceException
import javax.net.ssl.SSLException

/** Turns transport failures into actionable text for the Dashboard's *Last run* card. */
internal object FailureMessages {

    fun describe(error: Throwable?): String = when (error) {
        null -> "Backup failed."

        is ApiException -> error.message ?: "The server rejected the request."

        is UnknownServiceException ->
            "Android blocked the connection (network security policy). Install the current app build, " +
                "or point the server address at an https:// URL."

        is SSLException ->
            "TLS error: ${error.message ?: "the certificate was rejected"}. " +
                "Use an http:// address for the LAN server, or a certificate this phone trusts."

        else -> error.message ?: "Backup failed."
    }
}
