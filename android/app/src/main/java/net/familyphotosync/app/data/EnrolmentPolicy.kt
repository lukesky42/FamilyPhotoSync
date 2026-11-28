package net.familyphotosync.app.data

/**
 * Decides whether the local "verified" ledger still applies after the enrolment changes.
 *
 * The ledger is only meaningful for the exact device record it was confirmed by: the token
 * identifies that record on the server, and the URL identifies the server. Re-pointing the phone
 * at a different server (or a re-created device with a new token) must therefore drop the ledger,
 * otherwise the client would skip every file as "already backed up" against a server that has
 * nothing.
 */
object EnrolmentPolicy {

    fun shouldResetHistory(previous: ServerConfig?, next: ServerConfig): Boolean {
        if (previous == null) return false

        val sameServer = previous.serverUrl.trimEnd('/')
            .equals(next.serverUrl.trimEnd('/'), ignoreCase = true)

        return !sameServer || previous.token != next.token
    }
}
