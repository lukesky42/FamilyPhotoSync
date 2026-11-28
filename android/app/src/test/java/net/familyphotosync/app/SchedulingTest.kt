package net.familyphotosync.app

import net.familyphotosync.app.data.ServerConfig
import net.familyphotosync.app.media.MediaIdentity
import net.familyphotosync.app.work.SyncScheduler
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import java.time.Duration
import java.time.Instant
import java.time.LocalDateTime
import java.time.LocalTime
import java.time.ZoneId

class SchedulingTest {

    @Test
    fun initial_delay_targets_the_configured_hour_within_a_day() {
        val delay = SyncScheduler.initialDelayMillis(2)

        assertTrue("delay must be positive", delay > 0)
        assertTrue("delay must be at most 24h", delay <= Duration.ofDays(1).toMillis())

        val now = LocalDateTime.now()
        var expectedNext = now.toLocalDate().atTime(LocalTime.of(2, 0))
        if (!expectedNext.isAfter(now)) expectedNext = expectedNext.plusDays(1)

        val scheduledAt = now.plus(Duration.ofMillis(delay))
        assertTrue(
            "scheduled $scheduledAt should be close to $expectedNext",
            Duration.between(scheduledAt, expectedNext).abs() < Duration.ofMinutes(1),
        )
    }

    @Test
    fun out_of_range_hours_are_clamped() {
        val early = SyncScheduler.initialDelayMillis(-5)
        val late = SyncScheduler.initialDelayMillis(99)

        assertTrue(early > 0 && early <= Duration.ofDays(1).toMillis())
        assertTrue(late > 0 && late <= Duration.ofDays(1).toMillis())
    }
}

class MediaIdentityTest {

    @Test
    fun ledger_key_identifies_the_media_row_and_its_capture_time() {
        assertEquals("42:1700000000000", MediaIdentity.ledgerKey(42, 1_700_000_000_000))
        assertEquals("42:1700000000001", MediaIdentity.ledgerKey(42, 1_700_000_000_001))
        assertEquals("43:1700000000000", MediaIdentity.ledgerKey(43, 1_700_000_000_000))
    }

    @Test
    fun capture_date_is_expressed_in_the_device_time_zone() {
        val epochMs = 1_700_000_000_000L
        val expected = Instant.ofEpochMilli(epochMs).atZone(ZoneId.systemDefault()).toLocalDateTime()

        assertEquals(expected, MediaIdentity.captureDateLocal(epochMs))
    }
}

class ServerConfigTest {

    @Test
    fun config_survives_a_json_round_trip() {
        // Guards the on-disk format: an update must not silently drop enrolled devices.
        val config = ServerConfig(
            deviceName = "LucaPhone",
            serverUrl = "http://192.168.1.50:5080",
            token = "token-value",
            retentionDays = 14,
            preferredSyncHour = 2,
        )

        val json = kotlinx.serialization.json.Json { encodeDefaults = true }
        val raw = json.encodeToString(ServerConfig.serializer(), config)
        val restored = json.decodeFromString(ServerConfig.serializer(), raw)

        assertEquals(config, restored)
    }
}
