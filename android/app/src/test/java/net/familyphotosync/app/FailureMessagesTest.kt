package net.familyphotosync.app

import net.familyphotosync.app.net.ApiException
import net.familyphotosync.app.sync.FailureMessages
import org.junit.Assert.assertTrue
import org.junit.Test
import java.net.UnknownServiceException
import javax.net.ssl.SSLHandshakeException

class FailureMessagesTest {

    @Test
    fun cleartext_block_is_explained() {
        // This is exactly what OkHttp throws when Android's network security policy forbids http://.
        val message = FailureMessages.describe(
            UnknownServiceException("CLEARTEXT communication to 192.168.1.208 not permitted by network security policy"),
        )

        assertTrue(message.contains("network security policy", ignoreCase = true))
        assertTrue(message.contains("https://"))
    }

    @Test
    fun tls_failure_suggests_http_or_a_trusted_certificate() {
        val message = FailureMessages.describe(SSLHandshakeException("Trust anchor for certification path not found."))

        assertTrue(message.contains("TLS error"))
        assertTrue(message.contains("http://"))
    }

    @Test
    fun api_errors_keep_the_server_status_text() {
        val message = FailureMessages.describe(ApiException("HTTP 503 Service Unavailable: nasUnavailable", 503))

        assertTrue(message.contains("503"))
    }

    @Test
    fun unknown_failures_fall_back_to_the_exception_text() {
        assertTrue(FailureMessages.describe(IllegalStateException("boom")).contains("boom"))
        assertTrue(FailureMessages.describe(null).isNotEmpty())
    }
}
