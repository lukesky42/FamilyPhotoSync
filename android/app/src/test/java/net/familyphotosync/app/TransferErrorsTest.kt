package net.familyphotosync.app

import net.familyphotosync.app.net.ApiException
import net.familyphotosync.app.net.TransferErrors
import net.familyphotosync.app.sync.FailureMessages
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.IOException
import java.net.SocketTimeoutException

class TransferErrorsTest {

    @Test
    fun oktthp_reports_a_stale_content_length() {        // Exactly what OkHttp's request-body sink raises for the two edited screenshots.
        assertTrue(TransferErrors.isSizeMismatch(IOException("expected 336134 bytes but received 336304")))
        assertTrue(TransferErrors.isSizeMismatch(IOException("expected 268105 bytes but received 268275")))
    }

    @Test
    fun a_stream_shorter_than_declared_is_the_same_problem() {
        assertTrue(TransferErrors.isSizeMismatch(IOException("expected 5000 bytes but received 4096")))
    }

    @Test
    fun unrelated_transport_failures_are_not_size_mismatches() {
        assertFalse(TransferErrors.isSizeMismatch(SocketTimeoutException("timeout")))
        assertFalse(TransferErrors.isSizeMismatch(ApiException("HTTP 503 Service Unavailable: nasUnavailable", 503)))
        assertFalse(TransferErrors.isSizeMismatch(IllegalStateException("expected something else")))
    }

    @Test
    fun the_cause_chain_is_inspected() {
        val wrapped = IOException("upload failed", IOException("expected 10 bytes but received 12"))

        assertTrue(TransferErrors.isSizeMismatch(wrapped))
    }

    @Test
    fun the_described_message_tells_the_user_what_to_do() {
        val message = FailureMessages.describe(IOException("expected 336134 bytes but received 336304"))

        assertTrue(message.contains("re-save", ignoreCase = true))
        assertTrue(message.contains("336134"))
    }
}
