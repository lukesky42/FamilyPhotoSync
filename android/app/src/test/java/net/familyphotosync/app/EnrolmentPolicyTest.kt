package net.familyphotosync.app

import net.familyphotosync.app.data.EnrolmentPolicy
import net.familyphotosync.app.data.ServerConfig
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class EnrolmentPolicyTest {

    private fun config(
        serverUrl: String = "http://192.168.1.50:5080",
        token: String = "token-a",
    ) = ServerConfig(
        deviceName = "LucaPhone",
        serverUrl = serverUrl,
        token = token,
        retentionDays = 14,
        automaticSyncEnabled = false,
    )

    @Test
    fun first_enrolment_has_no_history_to_reset() {
        assertFalse(EnrolmentPolicy.shouldResetHistory(null, config()))
    }

    @Test
    fun same_server_and_token_keeps_the_ledger() {
        assertFalse(EnrolmentPolicy.shouldResetHistory(config(), config()))
    }

    @Test
    fun trailing_slash_and_scheme_case_do_not_count_as_a_different_server() {
        assertFalse(
            EnrolmentPolicy.shouldResetHistory(
                config(serverUrl = "http://192.168.1.50:5080/"),
                config(serverUrl = "HTTP://192.168.1.50:5080"),
            ),
        )
    }

    @Test
    fun a_new_server_url_invalidates_the_ledger() {
        assertTrue(
            EnrolmentPolicy.shouldResetHistory(
                config(serverUrl = "http://localhost:5118"),
                config(serverUrl = "http://192.168.1.50:5080"),
            ),
        )
    }

    @Test
    fun a_new_token_invalidates_the_ledger() {
        assertTrue(EnrolmentPolicy.shouldResetHistory(config(token = "token-a"), config(token = "token-b")))
    }
}
