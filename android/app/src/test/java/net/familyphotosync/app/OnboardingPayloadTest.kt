package net.familyphotosync.app

import kotlinx.serialization.json.Json
import net.familyphotosync.app.data.OnboardingPayload
import net.familyphotosync.app.data.UploadResponse
import net.familyphotosync.app.data.VerifyResponse
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class OnboardingPayloadTest {

    private val json = Json { ignoreUnknownKeys = true }

    @Test
    fun parses_the_payload_emitted_by_the_server_qr() {
        // Shape produced by AndroidDeviceService.BuildQrPayload on the server.
        val raw = """{"v":1,"name":"LucaPhone","url":"http://192.168.1.50:5080","token":"abc123","retentionDays":10,"targetNasRoot":"\\\\192.168.1.50\\FamilyPhotos\\Luca","targetSubfolder":"LucaPhone"}"""

        val payload = json.decodeFromString<OnboardingPayload>(raw)

        assertEquals(1, payload.v)
        assertEquals("LucaPhone", payload.name)
        assertEquals("http://192.168.1.50:5080", payload.url)
        assertEquals("abc123", payload.token)
        assertEquals(10, payload.retentionDays)
        assertEquals("\\\\192.168.1.50\\FamilyPhotos\\Luca", payload.targetNasRoot)
        assertEquals("LucaPhone", payload.targetSubfolder)
    }

    @Test
    fun a_payload_without_the_nas_path_uses_the_server_default() {
        val raw = """{"v":1,"name":"Realme","url":"http://nas:5080","token":"t"}"""

        val payload = json.decodeFromString<OnboardingPayload>(raw)

        assertNull(payload.targetNasRoot)
        assertNull(payload.targetSubfolder)
    }

    @Test
    fun retention_defaults_to_null_when_the_server_omits_it() {
        val raw = """{"v":1,"name":"Realme","url":"http://nas:5080","token":"t"}"""

        val payload = json.decodeFromString<OnboardingPayload>(raw)

        assertNull(payload.retentionDays)
    }

    @Test(expected = Exception::class)
    fun rejects_a_payload_without_a_token() {
        json.decodeFromString<OnboardingPayload>("""{"v":1,"name":"Nope","url":"http://nas:5080"}""")
    }

    @Test
    fun parses_upload_and_verify_responses() {
        val upload = json.decodeFromString<UploadResponse>(
            """{"status":"stored","message":null,"sha256":"ab12","sizeBytes":42,"relativePath":"2026/11/28/LucaPhone/a.jpg","storedFileName":"a.jpg","capturedAtLocal":"2026-11-28T14:32:10","renamedForCollision":false}""",
        )

        assertEquals("stored", upload.status)
        assertEquals(42, upload.sizeBytes)
        assertEquals("2026/11/28/LucaPhone/a.jpg", upload.relativePath)
        assertFalse(upload.renamedForCollision)

        val verify = json.decodeFromString<VerifyResponse>("""{"exists":true,"relativePath":"x/y.jpg","sizeBytes":7}""")

        assertTrue(verify.exists)
        assertEquals(7L, verify.sizeBytes)
    }
}
